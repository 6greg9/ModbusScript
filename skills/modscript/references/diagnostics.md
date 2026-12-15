# 診斷代碼與修正方式

`modscript check` 與執行時回報的代碼。位置一律是 **1-based 行:欄**。

- **MS1xxx / MS2xxx**：靜態檢查（不連線就能發現）。有任何 Error 時 `run` 不會執行。
- **MS3xxx**：執行期錯誤，script 以 Failed 結束（`finally` 仍會執行）。發生在 `try` 區塊內、且有相符類別的 `catch` 時，改由 `catch` 處理，script 繼續執行（見 language.md 第 8 節）。

## 靜態檢查

| 代碼 | 嚴重度 | 原因 | 修正 |
|---|---|---|---|
| MS1001 | Error | 語法錯誤 | 見下方「常見語法錯誤」 |
| MS1101 | Error | 使用或用 `x = …` 指定未宣告的變數 | 第一次用 `let`；注意變數是區塊範圍，在 `if`/迴圈內宣告的變數出了區塊就沒了 → 改到外層先宣告；也檢查是不是打錯字 |
| MS1102 | Error | 寫入唯讀空間 `di`、`ir` | 寫入要用 `coil` 或 `hr`；確認暫存器表上的位址空間 |
| MS1103 | Error | `coil`/`di` 用了 `.bit` 或 `:type`（含 `:ascii`） | coil/di 本身就是單一 bit；拿掉修飾 |
| MS1104 | Error | bit 索引不在 0–15 | 32 位元的 bit 16–31 要讀 `hr[n+1].k`（依 byteorder 判斷哪個暫存器是高字） |
| MS1105 | Error | 範圍 `a > b`、位址超出 0–65535（one_based 為 1–65536）、或超過協定上限 | 讀 coil/di ≤ 2000、讀暫存器 ≤ 125、寫 coil ≤ 1968、寫暫存器 ≤ 123；超過就拆成多行 |
| MS1106 | Error | 範圍長度不是型別暫存器數的整數倍 | `hr[0..3]:f32`（4 個暫存器 = 2 個 f32）；`hr[0..2]:f32` 不行 |
| MS1107 | Error | `break` 或 `continue` 不在迴圈內（副程式內要在副程式自己的迴圈裡，不能跳出副程式） | 只能用在 `repeat`/`while`/`loop`；要提前結束 script 用 `fail` |
| MS1108 | Error | 在第一個 `connect` 之前讀寫位址（含 finally 但整個檔案沒有 connect）；多台裝置時依裝置判斷：`plc.hr[0]` 要在 `connect … as plc` 之後 | 把 `connect` 放在最前面 |
| MS1109 | Error | `delay`/`for`/`every`/`timeout` 的值不是時間 | 加單位：`delay 500ms`，不是 `delay 500` |
| MS1110 | Error | 未知的 option key 或值 | 見 language.md 第 6 節；`wait_every` 的值要是時間 |
| MS1111 | Error | finally 內使用 `loop`、`while`、沒有 timeout 的 `wait`、`retry`（含 finally 呼叫的副程式內） | finally 有 5 秒上限：用 `repeat` 或加 `timeout`；finally 內的 `try` 可以用，但不能 `retry` |
| MS1112 | Error | `connect` 選項錯誤：未知 key（TCP 不能用 baud/parity/stopbits）、重複、值不合法、TCP 位址格式錯 | unit 1–247、parity `N`/`E`/`O`、stopbits 1/2、`"host:port"` |
| MS1113 | Error | `.bit` 和範圍或 `:type`（含 `:ascii`）一起用 | `hr[0].3` 只能單獨使用 |
| MS1114 | Error | 在 `catch` 內用 `let` 指定 `error_kind`、`error_code`、`error_message`、`error_line`、`error_device` | 它們是唯讀的；要保存就 `let` 到別的名稱 |
| MS1115 | Error | `catch` 的類別錯誤：未知的類別、同一個 `try` 中重複的類別、不指定類別的 `catch` 不是最後一個 | 類別只有 `fail` `check` `modbus` `comm` `script` `internal`；兜底的 `catch {` 放最後 |
| MS1116 | Error | `retry` 不在 `catch` 區塊內（副程式內要在副程式自己的 `catch` 裡） | `retry` 只能寫在 `catch` 裡；要重跑迴圈用 `loop` |
| MS1117 | Error | 裝置名稱錯誤：`名稱.hr[…]` 的名稱沒有 `connect … as 名稱`、或裝置名稱和變數（含 `repeat … as i`、錯誤變數）同名 | 檢查拼字；裝置和變數共用名稱，換一個名稱 |
| MS1118 | Error | 所有 `connect` 都有 `as`（沒有預設裝置），卻寫了沒有前綴的 `hr[0]` 或 `unit` | 加上裝置前綴 `plc.hr[0]`；或讓其中一個 `connect` 不加 `as` |
| MS1119 | Error | 不同裝置連到同一個端點（同一個 COM 埠或 `host:port`），`baud`、`parity`、`stopbits`、`timeout` 卻不一致 | 共用連線時只有 `unit` 可以不同；把設定改成一樣 |
| MS1120 | Error | 副程式名稱錯誤：呼叫沒有定義的副程式、重複定義、和變數 / 裝置 / `catch` 變數同名、參數重名或和裝置 / 常數同名、引數數量不符 | 檢查拼字與引數個數；參數改成不和裝置同名（例如 `dev`） |
| MS1121 | Error | 呼叫副程式寫在單獨一行、`let` / `x =` 右邊以外的地方（`if f(x)`、`wait f(x)`、`hr[0] = f(x)`、`f(g(x))`、`return f(x)`、插值） | 先 `let v = f(x)`，再用 `v` |
| MS1122 | Error | 裝置參數用錯：把裝置參數當成值、呼叫時傳給裝置參數的不是裝置名稱、把裝置傳給一般參數 | 裝置參數只能當前綴 `dev.hr[0]`；呼叫時傳 `connect … as` 的名稱 |
| MS1123 | Error | `return` 用錯：在主程式或 `finally` 裡、同一個 `sub` 混用帶值與不帶值的 `return`、`let x = f()` 的 `f` 沒有回傳值 | 主程式要提早結束用 `fail` 或 `break`；`return` 全部帶值或全部不帶值 |
| MS1124 | Error | 遞迴呼叫（副程式直接或間接呼叫自己） | 改成迴圈 |
| MS1125 | Error | `sub` 不在檔案最上層（在區塊、`finally`、另一個 `sub` 內）；副程式內使用 `connect`、`option`、`unit` | `sub` 移到最上層；連線與 option 寫在主程式 |
| MS1126 | Error | `wait … for T timeout U` 的 T 比 U 長，條件不可能在逾時前持續成立那麼久 | 延長 `timeout`，或縮短 `for` |
| MS1127 | Error | `const` 用錯：寫在區塊、`finally` 或 `sub` 內；名稱重複或和裝置 / 副程式 / `catch` 變數同名；值讀了位址、用了變數 / `elapsed` / 呼叫 / 字串插值、用了後面才宣告的常數；值算不出來（型別不符、溢位、除以 0） | `const` 移到最上層；值只寫字面值、運算子和前面的常數，要讀裝置的值用 `let` |
| MS1128 | Error | `let`、`x = …` 或 `repeat … as` 指定常數 | 常數不能改；要會變的值換一個變數名稱 |
| MS2001 | Warning | `while` 條件永遠成立 | 改用 `loop { }` |
| MS2002 | Error | 迴圈內沒有會阻塞的動作（`delay`、`wait`、位址讀寫） | 加 `delay`，或確認邏輯；純計算的迴圈請改寫 |
| MS2003 | Warning | 變數或常數宣告了沒有使用（含 `repeat ... as i` 的 `i`） | 刪掉，或拿掉 `as i` |
| MS2004 | Warning | 會重試的 `catch`（含 `retry`，或 `try` 在迴圈內）裡沒有 `delay` 或 `wait` | 在 `catch` 裡加 `delay`（例如 `delay 5s`），避免連線被拒時高速重試 |
| MS2005 | Warning | 副程式沒有被呼叫，或只被沒有使用的副程式呼叫（不會執行） | 刪掉，或檢查呼叫的名稱 |

### 常見語法錯誤（MS1001）

| 寫法 | 問題 | 正確寫法 |
|---|---|---|
| `loop { delay 1s }` | 區塊內陳述句要換行 | 拆成三行 |
| `}` 換行後才寫 `else {` | `else` 要和 `}` 同一行 | `} else {` |
| `}` 換行後才寫 `catch {` | `catch` 要和 `}` 同一行 | `} catch comm {` |
| `try { }` 後面沒有 `catch` | `try` 至少要有一個 `catch` | 加上 `} catch {` |
| `hr[0] = 1; hr[1] = 2` | 沒有 `;`，一行一個陳述句 | 拆成兩行 |
| `delay 1.5s` | 時間只能是整數 | `delay 1500ms` |
| `log hr[0]` | `log` 只接受字串 | `log "{hr[0]}"` |
| `let unit = 1`、`let timeout = 5s`、`let continue = 1`、`let sub = 1`、`let elapsed = 0` | 保留字不能當變數名 | 換名稱，例如 `slave`、`limit` |
| `log "tab\t"` | 不支援的跳脫 | 只有 `\"` `\\` `\n` |
| `log "{x"` / `log "a}b"` | 插值沒關 / 單獨的 `}` | `{x}`；大括號本身寫 `{{` `}}` |
| `hr[0].n`（n 是變數） | bit 必須是整數字面值 | 用位元運算：`(hr[0] >> n) & 1` |
| `0X10`、`.5`、`1e3` | 不支援的數字格式 | `0x10`、`0.5`、`1000` |
| `finally { }` 後面還有陳述句 | finally 必須在檔案最後 | 移到最後 |
| `wiat ...` | 未知的陳述句 | 訊息會指出那個字 |
| `i += 1`、`i -= 1` | 沒有複合指定 | `i = i + 1` |

## 執行期錯誤

「類別」是 `catch` 用的名稱（`} catch comm {`），錯誤的類別也可以在 `catch` 內用 `error_kind` 讀到。

| 代碼 | 類別 | 原因 | 處理 |
|---|---|---|---|
| MS3001 | `fail` | 執行到 `fail` | script 自己判定的失敗，看訊息 |
| MS3002 | `check` | `expect` 不成立（含 `expect … else fail "…"`） | 裝置狀態不符預期 |
| MS3003 | `check` | `wait` 逾時（訊息含輪詢次數與最後值；有 `for` 時含最長連續成立多久；含 `else fail`） | 確認條件、位址、bit、型別；或延長 timeout |
| MS3004 | `check` | `while` 逾時 | 同上 |
| MS3101 | `modbus` | Modbus exception response（附功能碼與 exception code） | 01 不支援的功能碼（試 `option write_mode = fc16`）、02 位址不存在（檢查 0/1-based）、03 值不合法、04 裝置故障、06 忙碌 |
| MS3102 | `comm` | Modbus 逾時（裝置沒回應；拔線通常也是這個；有名稱的裝置訊息會加上「（裝置 名稱）」） | unit id、連線參數（baud/parity）、timeout、裝置是否在線。連線保留，下一筆交易前清空接收緩衝區 |
| MS3103 | `comm` | 連線錯誤（連不上、斷線、回應長度不足） | IP / port / COM 埠、防火牆、裝置是否在線。發生後連線立即關閉，要重新 `connect`；共用這個連線的其他裝置也會斷線（MS3104） |
| MS3104 | `comm` | 還沒 connect（或連線已因 MS3103 關閉）就讀寫；共用連線的裝置一起受影響，訊息會指出裝置名稱 | 先 `connect`；每台裝置要用自己的 `connect … as 名稱` 重新連線 |
| MS3201 | `script` | 型別錯誤（例如 Bool 做算術、Float 寫進整數暫存器、條件是 Float、字串用 `==` `!=` 以外的運算、數值寫進 `:ascii`） | 依訊息修正；整數暫存器寫整數 |
| MS3202 | `script` | 值超出範圍（寫入 u16 的 70000、coil 寫 2、陣列長度不符、`repeat` 負數、unit 超出 1–247、`:ascii` 寫入的字串比範圍長或含非 ASCII 字元） | 不會截斷；自己先轉換或檢查；`:ascii` 加大範圍或縮短字串 |
| MS3203 | `script` | 整數溢位或除以 0（含 `dt / 0ms`） | |
| MS3204 | `script` | 位址錯誤（執行時才算出的位址超出範圍、範圍反向） | |
| MS3205 | `script` | 寫入唯讀空間 | |
| MS3206 | `script` | 變數未宣告（執行期） | |
| MS3207 | `script` | 連到同一個端點的裝置設定不一致（位址字串有插值，執行時才知道端點） | 同 MS1119 |
| MS3208 | `script` | 有回傳值的副程式執行到結尾都沒有 `return` 值 | 每條路徑最後都要 `return 值` |
| MS3301 | （無法攔截） | finally 超過 5 秒 | 縮短 finally；裡面的 `wait` 加短 timeout |
| MS3999 | `internal` | 內部錯誤 | 回報 bug |

## Modbus exception code

| code | 名稱 | 常見原因 |
|---|---|---|
| 01 | Illegal Function | 裝置不支援該功能碼（例如只支援 FC16 寫入 → `option write_mode = fc16`） |
| 02 | Illegal Data Address | 位址不存在、位址差 1（0/1-based）、範圍超出裝置的暫存器表 |
| 03 | Illegal Data Value | 值或數量不被裝置接受 |
| 04 | Slave Device Failure | 裝置內部錯誤 |
| 06 | Slave Device Busy | 稍後再試（ModScript 不自動重試；可用 `catch modbus` + `delay` + `retry`） |
