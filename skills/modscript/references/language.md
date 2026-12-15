# ModScript 語言參考

ModScript（副檔名 `.mbs`，UTF-8）是操作 Modbus 裝置的腳本語言。執行器**逐行**執行，每一行都看得到它產生的 Modbus 封包，可以單步、下斷點、隨時停止。

本文件描述的是**實作的行為**（含 `docs/decisions.md` 記錄的補充），以本文件為準。文件中所有 ` ```mbs ` 範例都會由測試餵給靜態檢查，確保與實作一致。

---

## 1. 最小範例

```mbs
connect tcp "192.168.1.10:502" unit 1 timeout 1s

hr[100] = 1234                      // 寫入保持暫存器（FC06）
let speed = ir[10]:i32              // 讀 2 個輸入暫存器，組成 32 位元有號整數
log "speed = {speed}"

wait di[0] == ON every 100ms timeout 5s else fail "沒有就緒"

finally {
    coil[0] = OFF                   // 不論成功、失敗或被停止都會執行
}
```

---

## 2. 詞法

| 項目 | 規則 |
|---|---|
| 陳述句 | **一行一個**，以換行結束，沒有 `;` |
| 區塊 | `{` 必須和陳述句在同一行；`}` 獨立一行；`else` 必須寫成 `} else {` |
| 註解 | `//` 或 `#` 到行尾 |
| 整數 | `123`、`0x00FF`（前綴必須是小寫 `0x`）；負數用一元 `-`：`-5` |
| 浮點數 | `3.14`；小數點兩側都要有數字（`.5`、`5.`、`1e3` 都不合法） |
| 時間 | **整數** + 單位：`500ms`、`5s`、`2m`、`1h`；`1.5s` 不合法，請寫 `1500ms` |
| 布林 | `ON` / `OFF` / `true` / `false`（`ON` ≡ `true`），大小寫固定 |
| 字串 | `"..."`，跳脫只支援 `\"`、`\\`、`\n`；`{expr}` 插值；`{{`、`}}` 表示大括號本身 |
| 名稱 | `[a-zA-Z_][a-zA-Z_0-9]*`，區分大小寫；不能用關鍵字 |

**保留字**（不能當變數名）：
`connect tcp rtu unit timeout option let const wait for every else fail delay expect log if repeat as while loop break continue try catch retry finally sub return not and or coil di hr ir u16 i16 u32 i32 f32 f64 ascii ON OFF true false elapsed`

> `baud`、`parity`、`stopbits`、option 的 key、`catch` 的類別名稱（`comm`、`check` 等）不是保留字。

### 區塊的寫法

```mbs
connect tcp "127.0.0.1"
if hr[0] > 10 {
    log "大"
} else if hr[0] > 5 {
    log "中"
} else {
    log "小"
}
```

區塊最後一個陳述句後面一定要換行，`loop { delay 1s }` 寫在同一行是**語法錯誤**：

```mbs
// expect: MS1001
connect tcp "127.0.0.1"
loop { delay 1s }
```

---

## 3. 位址

| 寫法 | 位址空間 | 讀（運算式中） | 寫（`=` 左邊） | 讀出的型別 |
|---|---|---|---|---|
| `coil[n]` | 0x 線圈 | FC01 | FC05；範圍 FC15 | Bool |
| `di[n]` | 1x 離散輸入 | FC02 | **唯讀** | Bool |
| `ir[n]` | 3x 輸入暫存器 | FC04 | **唯讀** | Int / Float |
| `hr[n]` | 4x 保持暫存器 | FC03 | FC06；多暫存器 FC16 | Int / Float |

索引可以是任何整數運算式（`hr[base + i]`）。預設是 **0-based 協定位址**：`hr[100]` 就是封包裡的位址 100。

### 修飾

| 修飾 | 意義 | 限制 |
|---|---|---|
| `[a..b]` | 範圍（含 a 與 b），讀出陣列、寫入陣列 | `a ≤ b` |
| `.k` | 暫存器的第 k 個 bit，讀出 Int 0/1 | 只能用在 `hr`、`ir`；k 必須是 0–15 的**整數字面值**；不能和範圍或 `:type` 並用 |
| `:type` | `u16`（預設）`i16` `u32` `i32` `f32` `f64` `ascii` | 只能用在 `hr`、`ir` |

| 型別 | 暫存器數 | 讀出 | 寫入允許值 |
|---|---|---|---|
| `u16` | 1 | Int 0–65535 | Int 0–65535 |
| `i16` | 1 | Int -32768–32767 | Int -32768–32767（二補數） |
| `u32` | 2 | Int | Int 0–4294967295 |
| `i32` | 2 | Int | Int -2147483648–2147483647 |
| `f32` | 2 | Float | Int 或 Float（|值| ≤ 3.4e38） |
| `f64` | 4 | Float | Int 或 Float |
| `ascii` | 每個 2 個字元 | String（範圍也是**一個**字串） | String（只限可列印 ASCII） |

- 範圍加型別：`hr[0..3]:f32` 是 2 個 f32（4 個暫存器）；範圍長度必須是型別暫存器數的整數倍。
- 一次存取上限（協定限制）：讀 coil/di 2000 點、讀暫存器 125 個、寫 coil 1968 點、寫暫存器 123 個。
- 超出範圍的值會讓 script **失敗**，不會截斷。整數型別不接受浮點數（`hr[0] = 2.0` 失敗，請寫 `2`）。
- f32 讀回時取「該 float 的最短十進位表示」：寫 `3.14` 讀回 `3.14`。

```mbs
connect tcp "127.0.0.1"
coil[0] = ON                          // FC05
coil[8..11] = [ON, OFF, 1, 0]         // FC15
hr[10] = 1234                         // FC06
hr[11]:i16 = -1                       // FC06，寫入 0xFFFF
hr[20]:f32 = 3.14                     // FC16，2 個暫存器
hr[30..33] = [1, 2, 3, 4]             // FC16
hr[40..43]:f32 = [1.5, 2.5]           // FC16，4 個暫存器
hr[50].3 = ON                         // 先 FC03 讀，改 bit 3，再 FC06 寫
let running = hr[50].3 == 1
let temps = ir[0..3]:f32              // 陣列 [Float, Float]
log "{running} {temps}"
```

### ASCII 字串（`:ascii`）

型號、序號、配方名稱這類文字，用 `:ascii` 把一段暫存器讀寫成字串。每個暫存器放 2 個字元。

```mbs
connect tcp "127.0.0.1"
let model = hr[100..104]:ascii        // 5 個暫存器，最多 10 個字元
log "型號 {model}"
if model == "ABC12" {
    log "符合"
}
hr[200..204]:ascii = "OK"             // 不足的部分補 0x00
```

- 讀取：依 `option ascii_order` 排列位元組，遇到第一個 `0x00` 就結束，再去掉尾端空白（前面、中間的空白保留）。不可列印的位元組（`0x01`–`0x1F`、`0x7F`–`0xFF`，例如 Big5 中文）寫成 `\xNN`。
- 寫入：值必須是字串；只接受可列印 ASCII（`0x20`–`0x7E`）；比範圍長會**失敗**（MS3202，不截斷），不足補 `0x00`。
- `option ascii_order = AB`（預設）：高位元組是第一個字元，`"AB"` 存成 `0x4142`；`BA`：低位元組在前，`"AB"` 存成 `0x4241`。和 `byteorder`（數值用）無關。
- 讀出來的字串和其他字串一樣，只能用在 `log`、`fail`、插值與 `==` / `!=`（區分大小寫）。
- 只支援 ASCII；中文（Big5、UTF-8）目前讀不了，會顯示成一串 `\xNN`。

### 1-based 位址與 Modicon 編號

PLC 手冊常寫 `40001`、`30001`、`10001`、`00001`。對應方式：

| 手冊 | 預設（zero_based） | `option addressing = one_based` |
|---|---|---|
| 40001 | `hr[0]` | `hr[1]` |
| 40101 | `hr[100]` | `hr[101]` |
| 30010 | `ir[9]` | `ir[10]` |
| 10005 | `di[4]` | `di[5]` |
| 00001 | `coil[0]` | `coil[1]` |

不確定手冊的編號是 0-based 還是 1-based 時，**要問使用者**，不要猜。

---

## 4. 值、型別與運算

### 值型別

| 型別 | 來源 |
|---|---|
| Int（64 位元） | 整數字面值、u16/i16/u32/i32 讀取、bit 讀取（0/1） |
| Float（double） | 浮點字面值、f32/f64 讀取 |
| Bool | `ON` `OFF` `true` `false`、比較結果、coil/di 讀取 |
| Duration | 時間字面值 |
| Array | 範圍讀取、陣列字面值 `[a, b, c]` |
| String | 字串字面值、`:ascii` 讀取、`catch` 內的 `error_kind` / `error_code` / `error_message`。可以存進變數；**只能**用在 `log`、`fail`、`connect`、插值，以及字串之間的 `==` / `!=` |

### 運算子（優先順序由高到低）

| 優先 | 運算子 | 說明 |
|---|---|---|
| 1 | `( )`、位址讀取、`[a, b]`、字面值、變數 | |
| 2 | 一元 `-`、`~` | `~` 是 64 位元反相：要 16 位元請寫 `~x & 0xFFFF` |
| 3 | `*` `/` `%` | `Int / Int` 是**整數除法**（向 0 截斷）；要小數請寫 `x / 2.0` |
| 4 | `+` `-` | |
| 5 | `<<` `>>` | 位移量 0–63 |
| 6 | `&` | 只能用在 Int |
| 7 | `\|` | 只能用在 Int |
| 8 | `==` `!=` `<` `<=` `>` `>=` | 不能連鎖（`a < b < c` 會失敗） |
| 9 | `not` | `not a == b` 是 `not (a == b)` |
| 10 | `and` | 短路求值 |
| 11 | `or` | 短路求值 |

### 型別規則

- Int 與 Float 混合運算得 Float。整數溢位、整數除以 0 → 失敗。浮點除以 0 依 IEEE（Infinity）。
- `==` / `!=`：Bool 和 Int 可以互比（`coil[0] == 1`、`hr[0].3 == ON` 都可以）；陣列逐元素比較；字串和字串比較內容（`error_code == "MS3103"`）。
- `<` 等大小比較：只能比數值與數值、時間與時間。
- 條件（`if`、`wait`、`while`、`expect`、`and`、`or`、`not`）只接受 Bool 或 Int（非 0 為真），Float 會失敗。
- Duration：可以加減 Duration、乘除數值（`500ms * 2`）、和 Duration 比較。Duration ÷ Duration 得到 **Int**（捨去小數）：`dt / 1ms` 是毫秒數、`dt / 1s` 是秒數；時間不能直接寫進暫存器，要先這樣換成數字。
- Bool 不能做算術（`ON + 1` 失敗）。

### 字串插值

`"{expr}"` 內是完整運算式，可以讀位址：`log "溫度 = {ir[0]:f32}"`。格式固定：整數十進位、浮點數最短可還原表示、布林 `ON`/`OFF`、陣列 `[1, 2, 3]`、時間 `500ms` `5s` `2m` `1h`。**不支援格式字串**（`{x:X4}` 不行）；插值內不能有字串或 `}`。

---

## 5. 陳述句

| 陳述句 | 語意 |
|---|---|
| `connect tcp "host[:port]" [unit n] [timeout T] [as name]` | TCP 連線。預設 port 502、unit 1、timeout 1s；`as` 見第 5 節「多台裝置」 |
| `connect rtu "COM3" [baud n] [parity N\|E\|O] [stopbits 1\|2] [unit n] [timeout T] [as name]` | RTU 連線。預設 9600、N、1 |
| `unit expr` | 切換**預設裝置**之後請求的 slave id（1–247），不重新連線 |
| `option key = value` | 見第 6 節，立即生效 |
| `位址 = expr` | 寫入 |
| `let name = expr` | 宣告變數；外層已有同名變數時是**重新指定** |
| `name = expr` | 改**已宣告**變數的值（`let`、`repeat … as`、副程式參數）；還沒宣告 → MS1101。外層有同名變數時改外層的 |
| `const NAME = expr` | 宣告常數；只能寫在檔案最上層，整個檔案（含副程式）都看得到。見第 5 節「常數」 |
| `wait cond [for T] [every T] [timeout T] [else fail "msg"]` | 輪詢直到條件成立；預設每 100ms；**沒寫 timeout 會一直等**。有 `for` 時條件要**連續**成立 T 才算過，見第 5 節「時間」 |
| `delay T` | 等待；T 必須是時間 |
| `expect cond [else fail "msg"]` | 不成立 → script 失敗 |
| `fail ["msg"]` | 立即失敗 |
| `log "..."` | 輸出訊息；**只接受字串字面值**（要印值請用插值 `log "{hr[0]}"`） |
| `if cond { } [else if cond { }] [else { }]` | 分支 |
| `repeat n [as i] { }` | n 在進入時求值一次（非負整數）；`i` 從 0 開始 |
| `while cond [timeout T] { }` | 條件迴圈；超過 timeout → 失敗 |
| `loop { }` | 無窮迴圈；只能用 `break`、`fail` 或外部 Stop 結束 |
| `break` | 跳出最內層迴圈 |
| `continue` | 結束這一次迭代，進入最內層迴圈的下一次（`while` 重新判斷條件） |
| `try { } catch [類別, ...] { } ...` | 攔截區塊內的執行期錯誤；見第 8 節 |
| `retry` | 只能用在 `catch` 內：回到所屬 `try` 的開頭重新執行 |
| `sub name(a, b) { }` | 定義副程式；只能寫在檔案最上層。見第 5 節「副程式」 |
| `name(expr, ...)` | 呼叫副程式（單獨一行） |
| `let x = name(expr, ...)`、`x = name(expr, ...)` | 呼叫副程式並取得 `return` 的值 |
| `return [expr]` | 只能用在副程式內：回到呼叫端，可以帶回一個值 |
| `finally { }` | 只能有一個，必須在檔案**最後**；見第 7 節 |

- 沒有 `as` 的 `connect` 是**預設裝置**：位址不加前綴（`hr[0]`）就是對它讀寫。再 `connect` 一次（沒有 `as`）會關掉前一條。
- connect 的選項順序不限，`as name` 放在最後。`unit`、`timeout`、`baud`、`stopbits` 的值必須是字面值；位址字串直接寫死。

### 多台裝置

一支 script 可以同時連多台裝置：`connect … as 名稱`，之後用 `名稱.位址` 讀寫。

```mbs
connect tcp "192.168.1.10" as plc
connect rtu "COM3" baud 19200 unit 3 as meter
connect rtu "COM3" baud 19200 unit 5 as inverter
plc.hr[100] = meter.ir[0]
wait inverter.di[2] == ON timeout 5s
log "電表 {meter.ir[0]:f32} kW"
finally {
    plc.coil[0] = OFF
}
```

- 裝置名稱 = 連線 + unit。`plc.hr[0]` 的修飾照舊：`plc.hr[0..1]:f32`、`plc.hr[0].3`。
- 名稱必須先 `connect … as 名稱`（MS1117；在 `connect` 之前使用是 MS1108），也不能和變數同名（裝置和變數共用名稱）。
- 預設裝置（沒有 `as` 的 `connect`）可以和有名稱的裝置混用。所有 `connect` 都有 `as` 時，沒有前綴的位址與 `unit` 是 MS1118。
- `unit` 陳述句只切換預設裝置；有名稱的裝置要換 unit，就另外 `connect … unit n as 另一個名稱`。
- **同一個端點**（同一個 COM 埠、同一個 `host:port`）的裝置共用一條連線，只開一次；它們的 `baud`、`parity`、`stopbits`、`timeout` 必須一致，只有 `unit` 可以不同（MS1119；位址有插值時在執行期檢查，MS3207）。
- 同一個名稱再 `connect … as 名稱` 一次 → 那台裝置重新連線；共用的連線在沒有裝置使用後才關閉。
- 一次只做一件事：陳述句依序執行，沒有平行存取。
- `--trace`、log 檔與 GUI 封包面板會標出有名稱的裝置（`TX [plc] …`）。

### 副程式

同一段流程要做好幾次、或要對不同裝置各做一次時，寫成副程式（`sub`）。

```mbs
connect tcp "192.168.1.10" as plc
connect rtu "COM3" baud 19200 unit 3 as inv1
connect rtu "COM3" baud 19200 unit 5 as inv2

sub start_inverter(dev, hz) {
    dev.hr[0] = hz * 100
    dev.coil[0] = ON
    expect dev.coil[0] == ON else fail "變頻器沒有啟動"
}

sub average(dev, addr, n) {
    let sum = 0
    repeat n {
        sum = sum + dev.ir[addr]
        delay 100ms
    }
    return sum / n
}

start_inverter(inv1, 15)
start_inverter(inv2, 20)
let kw = average(inv1, 10, 5)
plc.hr[100] = kw

finally {
    inv1.coil[0] = OFF
    inv2.coil[0] = OFF
}
```

- **定義**：`sub` 只能寫在檔案最上層（不能放在區塊、`finally` 或另一個 `sub` 內），位置不限，可以先呼叫、檔案後面才定義；`finally` 仍然必須在最後。執行時跳過定義本身。
- **呼叫只能出現在兩個地方**：單獨一行，或 `let x = f(...)` / `x = f(...)` 的整個右邊（MS1121）。`if f(x) > 0`、`wait f(x)`、`hr[0] = f(x)`、`f(g(x))`、`return f(x)`、插值 `{f(x)}` 都不行，先 `let` 再用。
- **範圍隔離**：本體只看得到參數和自己 `let` 的變數，**看不到主程式的變數**（MS1101）；要用的值當參數傳進去。引數是複製進去的，副程式改不到呼叫端的變數，結果用 `return` 帶回。
- **裝置參數**：參數在本體內被當成前綴（`dev.hr[0]`）就是裝置參數，呼叫時要傳 `connect … as` 宣告的裝置名稱；把裝置參數當成值、或把裝置傳給一般參數都是 MS1122。預設裝置沒有名稱，不能當引數；本體內不加前綴的位址就是預設裝置。
- **return**：`return` 結束副程式；`return 值` 帶回一個值。同一個 `sub` 的 `return` 要全部帶值或全部不帶值；沒有回傳值的副程式不能用在 `let` / `x =` 右邊；主程式不能用 `return`（都是 MS1123）。有回傳值的副程式執行到結尾都沒有 `return` → MS3208。
- **不可以**：遞迴（MS1124）；本體內 `connect`、`option`、`unit`（MS1125，會影響副程式外的狀態）；參數或副程式和裝置、變數同名（MS1120）；引數數量不符（MS1120）。
- `break`、`continue`、`retry` 不能跨過副程式：本體內要有自己的迴圈 / `catch`（MS1107、MS1116）。
- 錯誤照常往外傳，呼叫端的 `try` / `catch` 攔得到；`error_line` 是實際出錯的那一行（可能在副程式內）。錯誤訊息附上**呼叫路徑**（「呼叫路徑：第 18 行 start_inverter(inv1, 15)」）。
- `finally` 呼叫的副程式也受 `finally` 的限制（不能有 `loop`、`while`、沒有 timeout 的 `wait`、`retry`；MS1111）。迴圈裡只有呼叫時，被呼叫的副程式裡有會阻塞的動作就算數（MS2002）。
- 沒有被呼叫的副程式是 MS2005（警告）。
- `--trace` 中，副程式內的行依呼叫深度縮排。GUI：F10 單步時呼叫那一行整個執行完才停，F11 進入副程式，Shift+F11 跳出。

```mbs
// expect: MS1121
connect tcp "127.0.0.1"

sub twice(x) {
    return x * 2
}

if twice(hr[0]) > 10 {
    log "大"
}
```

### 時間：`elapsed` 與 `wait … for`

`elapsed` 是從 script 開始到現在經過的時間（Duration，取到整數毫秒）。用它量測一段動作花了多久：

```mbs
connect tcp "127.0.0.1"
coil[0] = ON
let t0 = elapsed
wait coil[0] == ON timeout 5s else fail "沒有回應"
let dt = elapsed - t0
hr[200] = dt / 1ms                      // 回應時間（毫秒）寫給 PLC
expect dt < 2s else fail "回應太慢：{dt}"
```

- `elapsed` 是保留字，不能拿來當變數名稱；它不是變數，副程式裡也能用。
- 暫停（斷點、單步）的時間也算進去，所以單步執行時量到的時間沒有意義。
- 每次用到都重新取時間；同一個值要用兩次就先 `let`。
- 沒有牆上時間、日期或時間戳記；log 檔與 GUI 輸出每一行本來就有時間。

`wait 條件 for T`：條件要**連續**成立 T 才算過（壓力穩定、訊號去彈跳）。第一次看到成立開始計時，之後任何一次輪詢不成立就重新計時：

```mbs
connect tcp "127.0.0.1"
hr[10] = 600
wait hr[10] > 500 for 300ms every 100ms timeout 2s else fail "壓力沒有穩定"
```

- 只在輪詢的時間點觀察，兩次輪詢之間短暫不成立看不到；要更細就縮短 `every`。
- `timeout` 是從 `wait` 開始算的總時間。`for` 比 `timeout` 長是 MS1126；持續成立沒滿就逾時是 MS3003，訊息會附上最長連續成立了多久。
- 子句順序固定：`for`、`every`、`timeout`、`else`。
- trace 的 `WAIT` 行與 GUI 的等待資訊會顯示「已成立 200ms / 300ms」。

### 常數

`const` 給固定的值取名字：狀態碼、模式值、位址基底、設定點、時間。取代散在各處的數字，改值時只改一個地方。

```mbs
const MODE_STOP = 0
const MODE_RUN = 100
const BASE = 200                    // 這台裝置的參數區起點
const SETTLE = 300ms
const SETPOINTS = [250, 600, 1200]

connect tcp "127.0.0.1"

sub apply(sp) {
    hr[BASE] = sp                   // 副程式看得到常數，不用當參數傳
    delay SETTLE
    expect hr[BASE] == sp else fail "設定 {sp} 讀回 {hr[BASE]}"
}

hr[BASE + 1] = MODE_RUN
apply(250)
apply(600)
apply(1200)
expect hr[BASE + 1] == MODE_RUN
log "設定點 {SETPOINTS} 都通過"
hr[BASE + 1] = MODE_STOP
```

- **只能寫在檔案最上層**（不能放在 `if`、迴圈、`try`、`finally`、`sub` 內），慣例寫在檔案開頭。
- **整個檔案都看得到**：主程式、`finally`、**副程式**都可以直接用（副程式看不到主程式的變數，但看得到常數）。
- 值必須是**常數運算式**：字面值、陣列、運算子、**前面**已宣告的常數。不能讀位址、不能用變數、`elapsed`、副程式呼叫或字串插值（MS1127）。要用讀到的值請用 `let`。
- **不能重新指定**：`let MODE_RUN = …`、`MODE_RUN = …`、`repeat 3 as MODE_RUN` 是 MS1128。
- 值的型別就是一般的 Int、Float、Bool、時間、字串、陣列：`hr[7] == MODE_RUN` 就是整數比較。
- 靜態檢查會代入常數的值：`hr[BASE + 70000]` 照樣報位址超出範圍，`delay SETTLE` 照樣檢查是時間。
- `connect` 的選項（`timeout`、`baud`…）與 `option` 的值仍然要寫字面值。
- 名稱沒有大小寫規定，建議全大寫加底線，一眼看得出是常數。

### 變數範圍

變數是**區塊範圍**：在 `if` / 迴圈內 `let` 的新變數，離開區塊就不見了。要在區塊外使用，先在外面宣告，區塊內用 `名稱 = …` 改值（`let 名稱 = …` 也可以，外層有同名變數時同樣是重新指定）：

```mbs
connect tcp "127.0.0.1"
let found = -1                      // 先在外層宣告
repeat 10 as i {
    if hr[100 + i] == 0 {
        found = i                   // 改外層的 found
        break
    }
}
log "第一個為 0 的位址：{found}"
```

### 迴圈必須會阻塞

`repeat`、`while`、`loop` 的區塊裡至少要有一個「會阻塞」的動作（`delay`、`wait`、任何位址讀寫、`connect`；`while` 的條件有讀位址也算），否則是錯誤 MS2002（避免忙碌迴圈）。此外每次迭代之間至少間隔 1ms。

```mbs
// expect: MS2002
let n = 0
repeat 10 {
    n = n + 1
}
log "{n}"
```

---

## 6. option

| key | 值 | 預設 | 說明 |
|---|---|---|---|
| `byteorder` | `ABCD` `CDAB` `BADC` `DCBA` | `ABCD` | 32/64 位元型別的順序 |
| `addressing` | `zero_based` `one_based` | `zero_based` | 位址編號 |
| `write_mode` | `auto` `fc16` | `auto` | `fc16`：單一暫存器寫入也用 FC16（有些裝置不支援 FC06） |
| `ascii_order` | `AB` `BA` | `AB` | `:ascii` 每個暫存器內的字元順序（見第 3 節） |
| `wait_every` | 時間 | `100ms` | `wait` 預設輪詢週期 |

option 從該行起生效，影響後面所有陳述句。

### byteorder

以 32 位元值 `0x11223344`（位元組 A=11 B=22 C=33 D=44）為例，寫入 `hr[0]:u32` 後兩個暫存器的內容：

| byteorder | hr[0] | hr[1] | 常見稱呼 |
|---|---|---|---|
| `ABCD` | `0x1122` | `0x3344` | big-endian、高字在前 |
| `CDAB` | `0x3344` | `0x1122` | word swap、低字在前（很多 PLC） |
| `BADC` | `0x2211` | `0x4433` | byte swap |
| `DCBA` | `0x4433` | `0x2211` | little-endian |

64 位元（f64）：CDAB 是四個 word 整個反轉，BADC 是每個 word 內交換，DCBA 兩者都做。u16/i16 不受影響。不知道裝置用哪一種時要問使用者，或讀一個已知值（例如手冊上的版本號、固定的 f32 常數）比對。

---

## 7. 結束狀態與 finally

script 以 **Completed**（跑完）、**Failed**（`fail`、`expect`/`wait`/`while` 逾時或不成立、Modbus 錯誤、執行期錯誤）、**Stopped**（使用者按停止 / Ctrl+C）三種狀態結束。

`finally` 在三種狀態下**都會執行**：

- 先取消主程式（含進行中的 `delay`/`wait`），再用新的取消權杖執行 finally。
- 時間上限 5 秒，超過即中止並回報。
- finally 內的錯誤不會蓋掉原本的結束狀態，另外回報。
- finally 內**不可**使用 `loop`、`while`、沒有 timeout 的 `wait`、`retry`（MS1111）。可以用 `try`。
- finally 期間不會因為斷點、單步而停下。

**用途**：把裝置恢復到安全狀態（關掉啟動命令、清除寫入的旗標）。任何會改變裝置狀態的 script 都應該有 finally。

整支 script 只有一個 finally，在最後執行一次；它不會「跳回」主程式。錯誤發生後要繼續執行，用第 8 節的 `try` / `catch`。

---

## 8. 錯誤處理：try / catch / retry

沒有 `try` 時，任何執行期錯誤（MS3xxx）都會讓 script 失敗。寫在 `try` 區塊內的錯誤，可以由 `catch` 依**類別**處理：

| 類別 | 代碼 | 什麼時候 |
|---|---|---|
| `fail` | MS3001 | 執行到 `fail` |
| `check` | MS3002–MS3004 | `expect` 不成立、`wait` / `while` 逾時（含 `else fail "…"`） |
| `modbus` | MS3101 | 裝置回 exception response（通訊正常，但裝置拒絕） |
| `comm` | MS3102–MS3104 | 通訊問題：沒回應、斷線、連不上、尚未連線 |
| `script` | MS3201–MS3207 | script 本身的錯誤（型別、範圍、位址…） |
| `internal` | MS3999 | 內部錯誤 |

```mbs
connect tcp "127.0.0.1"
try {
    hr[0] = 1
    expect hr[1] == 1
} catch comm {
    log "通訊失敗：{error_message}"
} catch check, fail {
    log "狀態不符（第 {error_line} 行）"
} catch {
    log "其他錯誤 {error_kind} {error_code}"
}
```

規則：

- 錯誤發生時，`try` 剩下的陳述句不再執行，由**第一個類別相符**的 `catch` 處理，然後從 `try` 的下一行繼續。
- 不寫類別的 `catch` 攔截所有類別，只能放在**最後**（攔下前面沒接到的）。它也會攔下 `script` 類別，所以不建議在它裡面 `retry`。
- 沒有相符的 `catch` → 錯誤往外傳（外層的 `try`，最後是 script 失敗、執行 finally）。
- `catch` 內發生的錯誤也往外傳，不會被同一個 `try` 的其他 `catch` 攔截。在 `catch` 內 `fail` 就是「放棄」。
- 每個 `catch` 必須寫成 `} catch … {`（和 `}` 同一行），`try` 至少要有一個 `catch`。
- Stop 不是錯誤，不會進 `catch`；`retry` 也不會讓 Stop 失效。MS3301（finally 超時）無法攔截。
- `break`、`continue` 可以穿過 `try` / `catch`，作用在外層迴圈；`try` 內的 `continue` 不算錯誤，不會進 `catch`。

`catch` 內（含巢狀區塊）有五個**唯讀**變數（指定它們是 MS1114）：

| 變數 | 型別 | 內容 |
|---|---|---|
| `error_kind` | String | 類別，如 `"comm"` |
| `error_code` | String | 代碼，如 `"MS3103"` |
| `error_message` | String | 訊息 |
| `error_line` | Int | 發生錯誤的行號 |
| `error_device` | String | 發生錯誤的裝置名稱；預設裝置或和裝置無關的錯誤是 `""` |

**`retry`**：只能寫在 `catch` 內（MS1116），回到所屬 `try` 的開頭重新執行。`try` 區塊每次都是新的區塊範圍，外層變數會保留，可以用來計算次數。次數沒有上限；要放棄就在 `catch` 內 `fail`。會重試的 `catch` 裡一定要有 `delay` 或 `wait`，否則警告 MS2004。

**斷線後的連線**：

- MS3103（斷線、連不上）後連線**立即關閉**，重新 `connect` 前的讀寫都是 MS3104。不會自動重連。共用這條連線的所有裝置都會斷線，每台要用自己的 `connect … as 名稱` 重新連線。
- MS3102（逾時）保留連線，下一筆交易前清空接收緩衝區。拔線通常是 MS3102，不是 MS3103。
- 所以長時間執行的寫法是：**把 `connect` 放在 `try` 開頭**，`catch comm` 等一下再 `retry`，不管是哪種通訊錯誤都會重連。

```mbs
let failures = 0
try {
    connect tcp "192.168.1.10:502" timeout 2s
    failures = 0                    // 連上就把外層的計數歸零
    loop {
        wait di[0] == ON
        coil[0] = ON
        wait di[0] == OFF
        coil[0] = OFF
    }
} catch comm {
    failures = failures + 1
    log "通訊失敗第 {failures} 次：{error_code} {error_message}"
    if failures >= 10 {
        fail "連續 10 次通訊失敗，放棄"
    }
    delay 5s
    retry
}
finally {
    coil[0] = OFF
}
```

- 沒有「是否已連線」的查詢：連線狀態只有真的送一筆交易才知道，而在壞掉的連線上讀寫本來就會丟出 `comm` 類別的錯誤。
- 長時間只有 `delay`、沒有讀寫時，斷線要到下一次讀寫才會發現；需要及早發現就把 `delay` 拆短，中間插一個讀取當心跳。
- 被攔截的錯誤：CLI 以 warning 印到 stderr（不影響結束代碼），`--trace` 顯示 `CATCH` / `RETRY`；GUI 的輸出面板顯示「已攔截」，`try` 行顯示「重試 N 次」。

---

## 9. 讀取的時機與快取

- 位址**出現在運算式中就是讀取**，每次求值都會送封包。
- 同一個陳述句的一次求值中，相同的 `(裝置, unit, 空間, 起點, 長度, 型別)` 只讀一次：`let a = hr[0] + hr[0]` 只送一次 FC03。`hr[0].1` 與 `hr[0].2` 共用同一次讀取。
- `wait` 的每次輪詢、`while` 的每次條件檢查都是新的求值（會重新讀）。
- `if / else if` 的所有條件共用同一次求值的快取。
- 不同陳述句之間**沒有快取**：要比較同一時間點的多個值，先用一個 `let` 一次讀進陣列（`let r = hr[0..3]`）。陣列沒有索引語法，需要個別值時就各讀一次。

---

## 10. 不支援的功能

在運算式中呼叫副程式（先 `let`）、遞迴、import / 多個檔案、goto / 標籤（用 `retry` 或外層 `loop`）、自動重試或自動重連（用 `try` / `catch` + `retry` 自己寫）、平行存取多台裝置（陳述句一律依序執行）、`continue` / `break` 的標籤、格式字串、字串運算（串接、長度、子字串、取單一字元、與數字互轉、大小比較）、陣列索引 / 長度、時間戳記 / 日期 / 牆上時間（只有 `elapsed`）、Timer 物件（用 `let t0 = elapsed` 自己算）、FC22 mask write、Modbus slave 模式。需要這些時請告訴使用者目前做不到，並提出替代寫法（例如用 `repeat` 展開、用多個 `let`；要組合文字就用插值 `"{a}{b}"`）。

> 字串**可以**存進變數（`let name = "Pump-1"`、`let model = hr[0..4]:ascii`），也能重新指定與比對；不支援的是上面列的字串運算。
