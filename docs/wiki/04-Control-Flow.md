# 4. 等待與流程控制

[← 上一頁：變數、運算與 log](03-Variables-and-Expressions.md) ｜ [目錄](Home.md) ｜ [下一頁：finally 與錯誤處理 →](05-Errors-and-Finally.md)

## 固定等一段時間：`delay`

```mbs
connect tcp "192.168.1.10:502"

coil[4] = ON
delay 200ms                         // 時間一定要有單位
coil[4] = OFF
```

## 等裝置回應：`wait`

`wait` 會一直重複讀取，直到條件成立：

```mbs
connect tcp "192.168.1.10:502"

coil[0] = ON
wait di[0] == ON every 100ms timeout 5s else fail "5 秒內沒有進入運轉"
log "運轉中"
```

| 部分 | 意思 | 預設 |
|---|---|---|
| `di[0] == ON` | 要等的條件 | — |
| `every 100ms` | 多久讀一次 | 100ms（可用 `option wait_every` 改） |
| `timeout 5s` | 最多等多久，超過就失敗 | **沒寫就永遠等下去** |
| `else fail "..."` | 逾時時的錯誤訊息 | 系統預設訊息 |

> 等裝置的 `wait` **一定要寫 `timeout`**，並用 `else fail` 寫出看得懂的原因。

條件可以組合；同一次輪詢裡同一個位址只會讀一次：

```mbs
connect tcp "192.168.1.10:502"

wait ir[0]:f32 >= 49.5 and ir[0]:f32 <= 50.5 every 200ms timeout 30s else fail "頻率沒有穩定在 50 Hz"
log "頻率穩定"
```

上面這個 `wait` 只要**有一次**讀到 49.5–50.5 就會過。要「**持續**在範圍內 5 秒」才算穩定，加上 `for`：

```mbs
connect tcp "192.168.1.10:502"

wait ir[0]:f32 >= 49.5 and ir[0]:f32 <= 50.5 for 5s every 200ms timeout 30s else fail "頻率沒有穩定在 50 Hz"
log "頻率穩定"
```

- 第一次讀到成立就開始計時，之後只要有一次不成立就重新計時。
- `timeout` 是從 `wait` 開始算的總時間，要比 `for` 長（不然是錯誤 MS1126）。
- 子句的順序固定是 `for`、`every`、`timeout`、`else`。

## 量測時間：`elapsed`

`elapsed` 是從 script 開始到現在經過的時間。記下開始的時間，之後相減就知道花了多久：

```mbs
connect tcp "192.168.1.10:502"

coil[0] = ON
let t0 = elapsed
wait di[0] == ON timeout 5s else fail "沒有回應"
let dt = elapsed - t0
log "回應時間 {dt}"
expect dt < 2s else fail "回應太慢：{dt}"
```

- 時間不能直接寫進暫存器，要先除以單位換成數字：`hr[200] = dt / 1ms`（毫秒數）、`dt / 1s`（秒數，捨去小數）。
- 暫停（斷點、單步）的時間也算進去，所以單步執行時量到的時間沒有意義。
- 沒有日期或「現在幾點」；log 檔與輸出面板每一行本來就有時間。

完整的案例見 [examples/leak_test.mbs](../../examples/leak_test.mbs)：保壓（洩漏）測試。用 `elapsed` 量加壓花了多久、用 `wait … for` 等壓力穩定 2 秒，再用 `elapsed` 控制 5 秒的保壓量測，最後把時間換成毫秒數（`fill / 1ms`）寫回 PLC。

```powershell
modscript run examples/leak_test.mbs --sim --trace --set ir[0]=5000
```

## 檢查結果：`expect` 與 `fail`

`expect` 只檢查一次，不成立就讓 script 失敗；`fail` 是直接失敗：

```mbs
connect tcp "192.168.1.10:502"

hr[200] = 1500
expect hr[200] == 1500 else fail "寫入後讀回 {hr[200]}"
if ir[5] != 0 {
    fail "裝置回報異常代碼 {ir[5]}"
}
log "檢查通過"
```

## 條件：`if` / `else if` / `else`

```mbs
connect tcp "192.168.1.10:502"

let temp = ir[0]:f32
if temp > 80.0 {
    log "過熱"
} else if temp > 60.0 {
    log "偏高"
} else {
    log "正常"
}
```

`else` 一定要寫在 `}` 的同一行：`} else {`。

## 固定次數：`repeat`

```mbs
connect tcp "192.168.1.10:502"

repeat 11 as i {
    hr[100] = i * 100               // 0, 100, 200, ..., 1000
    delay 500ms
}
log "ramp 完成"
```

`as i` 是選用的，`i` 從 0 開始。用不到 `i` 就不要寫 `as i`。

## 條件迴圈：`while`

條件成立就繼續跑；可以加 `timeout` 避免跑不完：

```mbs
connect tcp "192.168.1.10:502"

let count = 0
while hr[50] != 0 timeout 20s {
    let count = count + 1
    delay 200ms
}
log "等了 {count} 次"
```

## 無窮迴圈：`loop` 與 `break`

`loop` 會一直跑，直到 `break`、`fail` 或使用者按停止（Ctrl+C）：

```mbs
connect tcp "192.168.1.10:502"

loop {
    log "壓力 = {ir[0]:f32} bar"
    if di[3] == ON {
        log "收到結束訊號"
        break
    }
    delay 1s
}
```

> 迴圈裡一定要有會「花時間」的動作（`delay`、`wait` 或讀寫位址），不然會出現錯誤 MS2002，避免把 CPU 跑滿。

## 跳過這一輪：`continue`

`continue` 結束這一次迭代，直接進入下一次（`repeat` 換下一個索引，`while` 重新判斷條件）。條件不符就跳過，不必把後面整段包進 `if`：

```mbs
connect tcp "192.168.1.10:502"

repeat 8 as ch {
    if hr[200 + ch] == 0 {
        continue                    // 這個通道沒有啟用，換下一個
    }
    log "通道 {ch} = {ir[ch]}"
}
```

`break` 和 `continue` 都只作用在**最內層**的迴圈，也可以寫在 `if`、`try`、`catch` 裡面。

## 切換 slave：`unit`

同一條 RTU 匯流排上有多台裝置時，用 `unit` 切換之後請求的 slave id（要同時操作不同的裝置，替每台取名字比較清楚，見 [8. 多台裝置](08-Multiple-Devices.md)）：

```mbs
connect rtu "COM3" baud 9600 parity N stopbits 1 unit 1

log "slave 1 狀態 = {hr[0]}"
unit 2
log "slave 2 狀態 = {hr[0]}"
```

[← 上一頁：變數、運算與 log](03-Variables-and-Expressions.md) ｜ [目錄](Home.md) ｜ [下一頁：finally 與錯誤處理 →](05-Errors-and-Finally.md)
