# 5. finally 與錯誤處理

[← 上一頁：等待與流程控制](04-Control-Flow.md) ｜ [目錄](Home.md) ｜ [下一頁：完整範例 →](06-Examples.md)

## script 怎麼結束

| 狀態 | 什麼時候 | CLI 結束代碼 |
|---|---|---|
| 完成（Completed） | 跑到最後一行 | 0 |
| 失敗（Failed） | `fail`、`expect` 不成立、`wait` 逾時、通訊錯誤、超出範圍… | 1 |
| 停止（Stopped） | 使用者按停止 / Ctrl+C | 2 |

## finally：無論如何都要做的事

如果 script 啟動了馬達，中途失敗或被停止，馬達不能就這樣一直轉。`finally` 區塊在**三種結束狀態下都會執行**：

```mbs
connect tcp "192.168.1.10:502"

coil[0] = ON                        // 啟動
hr[100] = 1500                      // 設定轉速
wait di[0] == ON timeout 5s else fail "沒有進入運轉"
delay 10s

finally {
    hr[100] = 0                     // 轉速歸零
    coil[0] = OFF                   // 關掉啟動命令
}
```

規則：

- 整支 script 只能有**一個** `finally`，而且必須放在**檔案最後**。
- finally 最多跑 5 秒。裡面不能用 `loop`、`while`、沒有 `timeout` 的 `wait`。
- 任何會改變裝置狀態的 script，都應該寫 `finally`。

## try / catch：錯誤發生後繼續跑

沒有 `try` 時，任何錯誤都會讓 script 失敗。把可能出錯的部分包進 `try`，錯誤就會交給 `catch` 處理，然後從 `try` 的下一行繼續：

```mbs
connect tcp "192.168.1.10:502"

try {
    hr[0] = 1
    expect hr[1] == 1 else fail "沒有 ACK"
} catch comm {
    log "通訊失敗：{error_message}"
} catch check, fail {
    log "狀態不符（第 {error_line} 行）：{error_message}"
}
log "繼續做下一步"
```

`catch` 後面寫要接的錯誤類別，不寫就是全部：

| 類別 | 什麼時候 |
|---|---|
| `comm` | 通訊問題：沒回應、斷線、連不上 |
| `modbus` | 裝置回 exception（通訊正常，但裝置拒絕，例如位址不存在） |
| `check` | `expect` 不成立、`wait` / `while` 逾時 |
| `fail` | 執行到 `fail` |
| `script` | script 本身寫錯（型別不對、值超出範圍…） |

`catch` 裡可以用四個變數：`error_kind`（類別）、`error_code`（如 `MS3103`）、`error_message`、`error_line`。

## retry：重來一次

`retry` 只能寫在 `catch` 裡，會回到 `try` 的開頭重新執行。用外層變數計算次數，太多次就放棄：

```mbs
connect tcp "192.168.1.10:502"

let tries = 0
try {
    let tries = tries + 1
    hr[10] = 1
    wait hr[11] == 1 timeout 3s else fail "沒有收到 ACK"
} catch check {
    if tries >= 3 {
        fail "試了 3 次都沒有 ACK"
    }
    log "第 {tries} 次沒有回應，1 秒後重試"
    delay 1s
    retry
}
log "收到 ACK"

finally {
    hr[10] = 0
}
```

> 會 `retry` 的 `catch` 裡一定要有 `delay` 或 `wait`，避免高速重試（否則會有警告 MS2004）。

## 斷線自動重連

ModScript 不會自動重連。要長時間執行，就把 `connect` 放在 `try` 的**開頭**，斷線時進 `catch comm`，等一下再 `retry`：

```mbs
let failures = 0
try {
    connect tcp "192.168.1.10:502" timeout 2s
    let failures = 0                // 連上就把計數歸零
    loop {
        log "壓力 = {ir[0]:f32} bar"
        delay 1s
    }
} catch comm {
    let failures = failures + 1
    log "通訊中斷（第 {failures} 次）：{error_message}"
    if failures >= 60 {
        fail "連續 60 次通訊失敗，放棄"
    }
    delay 5s
    retry
}
```

[← 上一頁：等待與流程控制](04-Control-Flow.md) ｜ [目錄](Home.md) ｜ [下一頁：完整範例 →](06-Examples.md)
