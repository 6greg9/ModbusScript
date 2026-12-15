# 3. 變數、運算與 log

[← 上一頁：位址與資料型別](02-Addresses-and-Types.md) ｜ [目錄](Home.md) ｜ [下一頁：等待與流程控制 →](04-Control-Flow.md)

## 變數：`let` 與 `=`

```mbs
connect tcp "192.168.1.10:502"

let target = 1500                   // 宣告
let speed = ir[10]                  // 把讀到的值存起來
target = target + 100               // 改值：直接寫 名稱 = …
hr[200] = target
log "目標 {target}，目前 {speed}"
```

- 第一次用 `let` 宣告，之後改值寫 `target = …`。沒宣告過就直接 `x = 1` 是錯誤（MS1101），打錯字的名稱因此會被抓到。`let target = …` 再寫一次也可以改值。
- 名稱用英文字母、數字、底線，區分大小寫。
- 關鍵字不能當變數名，例如 `unit`、`timeout`、`delay`、`hr`。
- 變數存的是**讀的那一刻的值**。`let speed = ir[10]` 之後 `speed` 不會自動更新，要最新值就再讀一次 `ir[10]`。

### 變數只在區塊內有效

在 `if`、迴圈裡**第一次** `let` 的變數，離開區塊就不見了。要在外面用，先在外面宣告，區塊裡用 `=` 改值：

```mbs
connect tcp "192.168.1.10:502"

let found = -1                      // 先在外層宣告
repeat 10 as i {
    if hr[100 + i] == 0 {
        found = i                   // 改外層的 found
        break
    }
}
log "第一個為 0 的位址：{found}"
```

## 常數：`const`

固定不變的值（狀態碼、模式值、位址起點、時間）用 `const` 取名字，比到處寫數字好讀，改值時也只改一個地方：

```mbs
const MODE_RUN = 100
const MODE_DONE = 300
const STATE = 7                     // 狀態暫存器的位址
const POLL = 200ms

connect tcp "192.168.1.10:502"

hr[STATE] = MODE_RUN
wait hr[STATE] == MODE_DONE every POLL timeout 10s else fail "沒有跑完"
log "完成"
```

- `const` 只能寫在檔案最上層，慣例放在開頭。
- 值只能是寫死的值和運算，例如 `100`、`500ms`、`BASE + 10`（`BASE` 是前面的常數）。不能讀位址、不能用變數。
- 常數不能改：`let MODE_RUN = 5` 是錯誤（MS1128）。會變的值請用 `let`。
- 副程式也看得到常數（見[副程式](09-Subroutines.md)）。

## 值的種類

| 種類 | 例子 |
|---|---|
| 整數 | `123`、`-5`、`0x00FF` |
| 浮點數 | `3.14`、`0.5`（小數點兩邊都要有數字，不能寫 `.5`） |
| 布林 | `ON`、`OFF`、`true`、`false`（`ON` 就是 `true`） |
| 時間 | `500ms`、`5s`、`2m`、`1h`（只能是整數：`1.5s` 要寫 `1500ms`） |
| 陣列 | `[1, 2, 3]`、`hr[0..3]` 讀出來的結果 |
| 字串 | `"Pump-1"`、`:ascii` 讀出來的結果 |

## 運算子

| 用途 | 運算子 | 例子 |
|---|---|---|
| 算術 | `+ - * / %` | `hr[0] * 10` |
| 比較 | `== != < <= > >=` | `ir[0] >= 100` |
| 邏輯 | `and or not` | `di[0] == ON and not coil[1]` |
| 位元 | `& \| ~ << >>` | `hr[1] & 0x00FF` |

要注意的地方：

- **整數 / 整數 = 整數**：`7 / 2` 是 `3`。要小數就寫 `7 / 2.0`。
- `coil[0] == 1` 和 `coil[0] == ON` 一樣，布林和 0/1 可以互比。
- `~` 是 64 位元反相，寫回 16 位元暫存器要加遮罩：`~x & 0xFFFF`。

```mbs
connect tcp "192.168.1.10:502"

let raw = ir[0]
let celsius = raw / 10.0            // 裝置回傳 0.1 °C 單位
let low_byte = hr[1] & 0x00FF
hr[2] = hr[2] | 0x0010              // 設 bit 4，其他 bit 不動
log "溫度 {celsius} °C，低位元組 {low_byte}"
```

## log 與字串插值

`log` 後面只能接**字串**。要印出值，用 `{...}` 把運算式放進字串裡：

```mbs
connect tcp "192.168.1.10:502"

let count = 3
log "開始"
log "count = {count}，兩倍是 {count * 2}"
log "溫度 = {ir[0]:f32} °C"         // 大括號裡可以直接讀位址
log "大括號本身要寫兩個：{{ }}"
```

> 沒有字串串接：`log "x=" + x` 不行，請寫 `log "x={x}"`。也沒有格式字串，`{x:X4}` 不行。

[← 上一頁：位址與資料型別](02-Addresses-and-Types.md) ｜ [目錄](Home.md) ｜ [下一頁：等待與流程控制 →](04-Control-Flow.md)
