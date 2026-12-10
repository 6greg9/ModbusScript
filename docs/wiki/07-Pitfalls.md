# 7. 常見錯誤

[← 上一頁：完整範例](06-Examples.md) ｜ [目錄](Home.md) ｜ [下一頁：多台裝置 →](08-Multiple-Devices.md)

## 對照表

| ✘ 錯誤寫法 | ✔ 正確寫法 | 原因 |
|---|---|---|
| `loop { delay 1s }` | `{` 後換行，`}` 獨立一行 | 一行只能有一個陳述句 |
| `}` 換行後再寫 `else` | `} else {` | `else` 要和 `}` 同一行 |
| `delay 500`、`timeout 5` | `delay 500ms`、`timeout 5s` | 時間一定要有單位 |
| `delay 1.5s` | `delay 1500ms` | 時間只能是整數 |
| `log hr[0]` | `log "{hr[0]}"` | `log` 只接受字串，值用插值 |
| `log "x=" + x` | `log "x={x}"` | 沒有字串串接 |
| `hr[0] = 2.0` | `hr[0] = 2` | 整數暫存器只能寫整數 |
| `x / 2` 期待 0.5 | `x / 2.0` | 整數 / 整數是整數除法 |
| `ir[0] = 1`、`di[0] = ON` | 改寫 `hr`、`coil` | `ir`、`di` 唯讀 |
| `let unit = 1` | `let unit_id = 1` | 關鍵字不能當變數名 |
| `while true { }` | `loop { }` | 無窮迴圈用 `loop` |
| `hr[0].n`（n 是變數） | `(hr[0] >> n) & 1` | bit 編號只能直接寫數字 |
| 用 `hr[40001]` 表示手冊的 40001 | `hr[0]` | 預設是 0-based 協定位址 |
| `wait di[0] == ON`（沒有 timeout） | 加 `timeout 5s else fail "..."` | 不然裝置沒反應時會永遠等 |

## 實際的錯誤訊息長什麼樣

`check` 和 `run` 會顯示檔名、行、欄、代碼和說明：

```text
test.mbs(2,7): error MS1109: delay 必須是時間（例如 500ms、5s），這裡是 整數
    delay 500
          ^^^
```

以下每個例子第一行的 `// expect:` 是它會得到的診斷代碼。

### 區塊寫在同一行（MS1001 語法錯誤）

```mbs
// expect: MS1001
connect tcp "192.168.1.10:502"
loop { delay 1s }
```

### 時間少了單位（MS1109）

```mbs
// expect: MS1109
connect tcp "192.168.1.10:502"
delay 500
```

### 迴圈裡沒有會花時間的動作（MS2002）

```mbs
// expect: MS2002
let n = 0
repeat 10 {
    let n = n + 1
}
log "{n}"
```

## 代碼分類

| 代碼 | 什麼時候發現 | 例子 |
|---|---|---|
| MS1xxx | 靜態檢查（語法、型別） | 少了單位、寫入唯讀位址、`else` 位置不對 |
| MS2xxx | 靜態檢查（可疑寫法） | 忙碌迴圈、變數沒用到、會重試卻沒有 delay |
| MS3xxx | 執行期 | `expect` 不成立、逾時、斷線、裝置回 exception、值超出範圍 |

`check` 有 Error 時 `run` 不會執行。Warning 不會擋住執行，但最好也處理掉。每個代碼的說明與修正方式見 [診斷代碼](../../skills/modscript/references/diagnostics.md)。

## 目前不支援的功能

自訂函式、import、goto、陣列索引（`a[0]`）、字串串接 / 長度 / 子字串、格式字串（`{x:X4}`）、平行存取多台裝置（可以連多台，但一次只做一件事，見 [8. 多台裝置](08-Multiple-Devices.md)）。

替代寫法：重複的步驟用 `repeat`；要個別的值就分別讀（`hr[0]`、`hr[1]`）；要組合文字就用插值 `"{a}{b}"`；要重來就用 `try` / `catch` + `retry`。

[← 上一頁：完整範例](06-Examples.md) ｜ [目錄](Home.md)
