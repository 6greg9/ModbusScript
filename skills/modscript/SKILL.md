---
name: modscript
description: 撰寫、修改、檢查與執行 ModScript（.mbs）腳本——一種逐行操作 Modbus TCP/RTU 裝置（PLC、變頻器、儀表）的腳本語言，使用 coil[]/di[]/ir[]/hr[] 位址、wait/expect/repeat/loop/finally 等陳述句。當使用者要讀寫 Modbus 暫存器、把測試或操作流程寫成腳本、把暫存器表轉成 script、解讀 MS1xxx/MS2xxx/MS3xxx 診斷、或使用 modscript check/run CLI 時使用，即使沒有明說「ModScript」也適用。
---

# ModScript

ModScript 是這個專案的 Modbus 腳本語言（`.mbs`，UTF-8）。執行器逐行執行，每一行都會送出對應的 Modbus 封包。本 skill 讓你能正確地寫出、驗證並（在使用者同意後）執行 script。

參考文件（需要細節時再讀）：

| 檔案 | 內容 |
|---|---|
| [references/language.md](references/language.md) | 完整語法與語意：位址、型別、運算子、每個陳述句、option、finally、讀取快取 |
| [references/cookbook.md](references/cookbook.md) | 常用寫法：連線、讀寫、握手、等待、ramp、測試流程、多台 slave、byteorder、bit 操作 |
| [references/diagnostics.md](references/diagnostics.md) | 每個 MSxxxx 代碼的原因與修正、常見語法錯誤、Modbus exception code |
| [references/cli.md](references/cli.md) | `modscript check/run/fmt`、`--json`、`--sim`、`--set`、結束代碼、trace 格式、格式規則 |

## 安全規則（一定要遵守）

Modbus 寫入會讓**真實設備動作**（馬達、閥門、加熱器）。

1. **沒有使用者明確同意，不要對真實裝置執行 `modscript run`**（沒有 `--sim` 的 run）。同意要針對這一次執行；寫完 script 不等於同意執行。
2. 不知道的裝置資訊**要問，不要猜**：IP / COM 埠與鮑率、unit id、位址是 0-based 還是 1-based（手冊上的 40001 是哪一個）、32 位元的 byteorder、每個暫存器的型別與單位。
3. 會改變裝置狀態的 script 一定要有 `finally`，把裝置恢復到安全狀態（關掉啟動命令、清除旗標、設定值歸零）。
4. 等待裝置的 `wait` 一定要加 `timeout`（沒加會一直等），並用 `else fail "..."` 寫出看得懂的失敗原因。
5. 無窮的 `loop` 要有 `break` 條件，或明確告訴使用者要用 Ctrl+C 停止。

## 工作流程

1. **收集資訊**：連線方式、unit、暫存器表（位址、空間、型別、單位、讀寫權限）、要做的步驟與判定條件。缺什麼就問。
2. **寫 script**：從下面的骨架開始；位址空間依暫存器表（可寫的是 `coil`、`hr`；`di`、`ir` 唯讀）。
3. **格式化並靜態檢查**，直到沒有 Error：
   ```powershell
   modscript fmt script.mbs --write
   modscript check script.mbs --json
   ```
   依 `code` 查 [diagnostics.md](references/diagnostics.md) 修正。Warning（MS2001、MS2003）也應該處理。
4. **模擬試跑**（不連線）：
   ```powershell
   modscript run script.mbs --sim --trace --set di[0]=ON --set hr[11]=1
   ```
   用 `--set` 預先給好裝置會回報的值，確認流程、log 與送出的封包（功能碼、位址、值）正確。
5. **交給使用者**：說明 script 會寫哪些位址、寫什麼值、finally 做什麼，以及哪些地方是你假設的。只有在使用者明確要求時才對真實裝置 run。

`modscript` 的取得方式見 [cli.md](references/cli.md)（在專案根目錄：`dotnet run --project src/ModScript.Cli -- check script.mbs --json`）。

## 骨架

```mbs
// 用途：<一句話描述>
// 裝置：<型號>，<暫存器表來源>
connect tcp "192.168.1.10:502" unit 1 timeout 1s
option byteorder = ABCD             // 依裝置設定；不確定就問

log "開始"
// ...步驟...
log "完成"

finally {
    // 把裝置恢復到安全狀態
    coil[0] = OFF
}
```

## 速查

```text
connect tcp "host:port" [unit n] [timeout 1s] [as name]
connect rtu "COM3" [baud 9600] [parity N|E|O] [stopbits 1|2] [unit n] [timeout 1s] [as name]
unit n                       切換預設裝置的 slave id
name.hr[n]                   多台裝置：對 connect … as name 的裝置讀寫
option byteorder = ABCD|CDAB|BADC|DCBA     option addressing = zero_based|one_based
option write_mode = auto|fc16              option wait_every = 100ms

coil[n] di[n] ir[n] hr[n]    讀（運算式中）/ 寫（= 左邊；di、ir 唯讀）
hr[a..b]                     範圍 → 陣列        hr[n].k   bit 0–15（k 為整數字面值）
hr[n]:u16|i16|u32|i32|f32|f64                    型別（hr、ir）

let x = expr                 宣告 / 重新指定（區塊範圍）
x = expr                     改已宣告變數的值；沒宣告 → MS1101
const NAME = expr            常數（最上層）；整個檔案含副程式都看得到；值只能是字面值與前面的常數
wait cond [for T] [every T] [timeout T] [else fail "msg"]     for：連續成立 T 才算過
elapsed                      從 script 開始的時間（Duration）；dt / 1ms 換成毫秒數（Int）
delay T                      expect cond [else fail "msg"]      fail "msg"
log "text {expr}"            只接受字串字面值；值用插值
if c { } else if c { } else { }     repeat n [as i] { }
while c [timeout T] { }      loop { }      break      continue
sub name(a, dev) { … }       副程式（最上層）；dev.hr[0] 使 dev 成為裝置參數
name(x, plc)                 呼叫（單獨一行）      let r = name(x, plc)   取回 return 的值
return [expr]                結束副程式；副程式看不到主程式的變數
finally { }                  最後、只能一個；不可用 loop/while/無 timeout 的 wait
```

## 最容易寫錯的地方

| 錯誤 | 正確 |
|---|---|
| `loop { delay 1s }`（區塊寫在同一行） | `{` 後換行，每個陳述句一行，`}` 獨立一行 |
| `}` 換行再寫 `else` | `} else {` |
| `delay 500`、`timeout 5` | 一定要有單位：`500ms`、`5s` |
| `delay 1.5s` | 時間只能是整數：`1500ms` |
| `log hr[0]`、`log "x=" + x` | `log "x = {hr[0]}"`（沒有字串串接） |
| `hr[0] = 2.0`、寫入 u16 的 70000 | 整數暫存器寫整數；超出範圍會失敗，不會截斷 |
| `x / 2` 期待 0.5 | Int / Int 是整數除法；寫 `x / 2.0` |
| `hr[0] = dt`（dt 是時間） | 時間不能直接寫入；`hr[0] = dt / 1ms` 換成毫秒數 |
| 用迴圈 + 計數判斷「持續成立 10 秒」 | `wait cond for 10s timeout 1m` |
| `ir[0] = 1`、`di[0] = ON` | `ir`、`di` 唯讀；寫入用 `hr`、`coil` |
| `let unit = 1`、`let timeout = 5s` | 關鍵字不能當變數名 |
| 在 `if`/迴圈內 `let` 新變數，區塊外使用 | 先在外層 `let`，區塊內用 `x = …` 改值 |
| `x = 1`（x 還沒宣告）、`i += 1` | 第一次用 `let x = 1`；沒有 `+=`，寫 `i = i + 1` |
| 迴圈內只有 `let`、`log` | 迴圈必須有 `delay`、`wait` 或位址讀寫（MS2002） |
| `while true { }` | 用 `loop { }` |
| `if f(x) > 0`、`hr[0] = f(x)` | 呼叫只能單獨一行或在 `let` / `x =` 右邊：`let v = f(x)` 再用 `v`（MS1121） |
| 副程式內用主程式的變數 | 副程式看不到主程式的變數；當參數傳進去，固定的值改用 `const` |
| `hr[0].n`（n 是變數） | `(hr[0] >> n) & 1` |
| `~x` 寫回暫存器 | `~x & 0xFFFF`（`~` 是 64 位元） |
| 用 `hr[40001]` 表示手冊的 40001 | 40001 = `hr[0]`（或 `option addressing = one_based` 後 `hr[1]`） |
| 32 位元值看起來錯亂 | byteorder 不對；試 `CDAB`，並讀原始暫存器 `hr[n..n+1]` 比對 |

## 不支援

在運算式中呼叫副程式、遞迴、import、goto / 標籤、自動重試 / 自動重連、平行存取多台裝置（多台裝置可以，但依序執行）、字串運算（串接、長度、子字串、與數字互轉；字串變數本身可以用）、陣列索引、格式字串（`{x:X4}`）、時間戳記 / 日期（只有 `elapsed`：從 script 開始的時間）、Timer 物件（用 `let t0 = elapsed`）。需要時告訴使用者，並用 `repeat`、多個 `let`、`wait` 等方式改寫；斷線後要繼續跑，用 `try` / `catch comm` + `delay` + `retry`，並把 `connect` 放在 `try` 開頭（見 language.md 第 8 節）。
