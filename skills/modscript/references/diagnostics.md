# 診斷代碼與修正方式

`modscript check` 與執行時回報的代碼。位置一律是 **1-based 行:欄**。

- **MS1xxx / MS2xxx**：靜態檢查（不連線就能發現）。有任何 Error 時 `run` 不會執行。
- **MS3xxx**：執行期錯誤，script 以 Failed 結束（`finally` 仍會執行）。

## 靜態檢查

| 代碼 | 嚴重度 | 原因 | 修正 |
|---|---|---|---|
| MS1001 | Error | 語法錯誤 | 見下方「常見語法錯誤」 |
| MS1101 | Error | 使用未宣告的變數 | 先 `let`；注意變數是區塊範圍，在 `if`/迴圈內宣告的變數出了區塊就沒了 → 改到外層先宣告 |
| MS1102 | Error | 寫入唯讀空間 `di`、`ir` | 寫入要用 `coil` 或 `hr`；確認暫存器表上的位址空間 |
| MS1103 | Error | `coil`/`di` 用了 `.bit` 或 `:type` | coil/di 本身就是單一 bit；拿掉修飾 |
| MS1104 | Error | bit 索引不在 0–15 | 32 位元的 bit 16–31 要讀 `hr[n+1].k`（依 byteorder 判斷哪個暫存器是高字） |
| MS1105 | Error | 範圍 `a > b`、位址超出 0–65535（one_based 為 1–65536）、或超過協定上限 | 讀 coil/di ≤ 2000、讀暫存器 ≤ 125、寫 coil ≤ 1968、寫暫存器 ≤ 123；超過就拆成多行 |
| MS1106 | Error | 範圍長度不是型別暫存器數的整數倍 | `hr[0..3]:f32`（4 個暫存器 = 2 個 f32）；`hr[0..2]:f32` 不行 |
| MS1107 | Error | `break` 不在迴圈內 | 只能用在 `repeat`/`while`/`loop`；要提前結束 script 用 `fail` |
| MS1108 | Error | 在第一個 `connect` 之前讀寫位址（含 finally 但整個檔案沒有 connect） | 把 `connect` 放在最前面 |
| MS1109 | Error | `delay`/`every`/`timeout` 的值不是時間 | 加單位：`delay 500ms`，不是 `delay 500` |
| MS1110 | Error | 未知的 option key 或值 | 見 language.md 第 6 節；`wait_every` 的值要是時間 |
| MS1111 | Error | finally 內使用 `loop`、`while`、沒有 timeout 的 `wait` | finally 有 5 秒上限：用 `repeat` 或加 `timeout` |
| MS1112 | Error | `connect` 選項錯誤：未知 key（TCP 不能用 baud/parity/stopbits）、重複、值不合法、TCP 位址格式錯 | unit 1–247、parity `N`/`E`/`O`、stopbits 1/2、`"host:port"` |
| MS1113 | Error | `.bit` 和範圍或 `:type` 一起用 | `hr[0].3` 只能單獨使用 |
| MS2001 | Warning | `while` 條件永遠成立 | 改用 `loop { }` |
| MS2002 | Error | 迴圈內沒有會阻塞的動作（`delay`、`wait`、位址讀寫） | 加 `delay`，或確認邏輯；純計算的迴圈請改寫 |
| MS2003 | Warning | 變數宣告了沒有使用（含 `repeat ... as i` 的 `i`） | 刪掉，或拿掉 `as i` |

### 常見語法錯誤（MS1001）

| 寫法 | 問題 | 正確寫法 |
|---|---|---|
| `loop { delay 1s }` | 區塊內陳述句要換行 | 拆成三行 |
| `}` 換行後才寫 `else {` | `else` 要和 `}` 同一行 | `} else {` |
| `hr[0] = 1; hr[1] = 2` | 沒有 `;`，一行一個陳述句 | 拆成兩行 |
| `delay 1.5s` | 時間只能是整數 | `delay 1500ms` |
| `log hr[0]` | `log` 只接受字串 | `log "{hr[0]}"` |
| `let unit = 1`、`let timeout = 5s` | 保留字不能當變數名 | 換名稱，例如 `slave`、`limit` |
| `log "tab\t"` | 不支援的跳脫 | 只有 `\"` `\\` `\n` |
| `log "{x"` / `log "a}b"` | 插值沒關 / 單獨的 `}` | `{x}`；大括號本身寫 `{{` `}}` |
| `hr[0].n`（n 是變數） | bit 必須是整數字面值 | 用位元運算：`(hr[0] >> n) & 1` |
| `0X10`、`.5`、`1e3` | 不支援的數字格式 | `0x10`、`0.5`、`1000` |
| `finally { }` 後面還有陳述句 | finally 必須在檔案最後 | 移到最後 |
| `wiat ...` | 未知的陳述句 | 訊息會指出那個字 |

## 執行期錯誤

| 代碼 | 原因 | 處理 |
|---|---|---|
| MS3001 | 執行到 `fail` | script 自己判定的失敗，看訊息 |
| MS3002 | `expect` 不成立 | 裝置狀態不符預期 |
| MS3003 | `wait` 逾時（訊息含輪詢次數與最後值） | 確認條件、位址、bit、型別；或延長 timeout |
| MS3004 | `while` 逾時 | 同上 |
| MS3101 | Modbus exception response（附功能碼與 exception code） | 01 不支援的功能碼（試 `option write_mode = fc16`）、02 位址不存在（檢查 0/1-based）、03 值不合法、04 裝置故障、06 忙碌 |
| MS3102 | Modbus 逾時（裝置沒回應） | unit id、連線參數（baud/parity）、timeout、裝置是否在線 |
| MS3103 | 連線錯誤（連不上、斷線、回應長度不足） | IP / port / COM 埠、防火牆、裝置是否在線 |
| MS3104 | 還沒 connect 就讀寫 | 先 `connect` |
| MS3201 | 型別錯誤（例如 Bool 做算術、Float 寫進整數暫存器、條件是 Float） | 依訊息修正；整數暫存器寫整數 |
| MS3202 | 值超出範圍（寫入 u16 的 70000、coil 寫 2、陣列長度不符、`repeat` 負數、unit 超出 1–247） | 不會截斷；自己先轉換或檢查 |
| MS3203 | 整數溢位或除以 0 | |
| MS3204 | 位址錯誤（執行時才算出的位址超出範圍、範圍反向） | |
| MS3205 | 寫入唯讀空間 | |
| MS3206 | 變數未宣告（執行期） | |
| MS3301 | finally 超過 5 秒 | 縮短 finally；裡面的 `wait` 加短 timeout |
| MS3999 | 內部錯誤 | 回報 bug |

## Modbus exception code

| code | 名稱 | 常見原因 |
|---|---|---|
| 01 | Illegal Function | 裝置不支援該功能碼（例如只支援 FC16 寫入 → `option write_mode = fc16`） |
| 02 | Illegal Data Address | 位址不存在、位址差 1（0/1-based）、範圍超出裝置的暫存器表 |
| 03 | Illegal Data Value | 值或數量不被裝置接受 |
| 04 | Slave Device Failure | 裝置內部錯誤 |
| 06 | Slave Device Busy | 稍後再試（ModScript 不自動重試） |
