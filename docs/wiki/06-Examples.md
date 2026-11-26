# 6. 完整範例

[← 上一頁：finally 與錯誤處理](05-Errors-and-Finally.md) ｜ [目錄](Home.md) ｜ [下一頁：常見錯誤 →](07-Pitfalls.md)

這一頁示範怎麼從「暫存器表 + 要做的事」寫成一支 script。位址只是示意，實際請依你的裝置手冊。

## 範例 1：變頻器啟動測試

### 已知條件

- Modbus TCP，IP `192.168.1.20`，unit 1；32 位元值低字在前（CDAB）。
- 暫存器表（0-based）：

| 位址 | 空間 | 型別 | 說明 |
|---|---|---|---|
| `coil[0]` | 線圈 | — | 運轉命令 |
| `di[0]` | 離散輸入 | — | 運轉中 |
| `di[1]` | 離散輸入 | — | 故障 |
| `hr[100]` | 保持 | u16 | 頻率設定（0.01 Hz） |
| `ir[0]` | 輸入 | f32 | 輸出頻率（Hz） |
| `ir[10]` | 輸入 | u16 | 故障代碼 |

### 要做的事

1. 確認沒有故障。
2. 設定 30 Hz，送出運轉命令，等它進入運轉。
3. 等輸出頻率穩定在 29.5–30.5 Hz，維持 10 秒，期間不能故障。
4. 不論結果如何，最後都要停機、設定歸零。

### script

```mbs
// 用途：變頻器 30 Hz 啟動測試
connect tcp "192.168.1.20:502" unit 1 timeout 1s
option byteorder = CDAB

log "1. 檢查待機狀態"
expect di[1] == OFF else fail "啟動前就有故障，代碼 {ir[10]}"

log "2. 設定 30 Hz 並啟動"
hr[100] = 3000                      // 0.01 Hz 單位
coil[0] = ON
wait di[0] == ON timeout 5s else fail "5 秒內沒有進入運轉"

log "3. 等頻率穩定"
wait ir[0]:f32 >= 29.5 and ir[0]:f32 <= 30.5 every 200ms timeout 20s else fail "頻率沒有穩定（最後 {ir[0]:f32} Hz）"
repeat 10 {
    expect di[1] == OFF else fail "運轉中發生故障，代碼 {ir[10]}"
    log "輸出 {ir[0]:f32} Hz"
    delay 1s
}
log "測試通過"

finally {
    coil[0] = OFF                   // 停機
    hr[100] = 0                     // 設定歸零
}
```

### 試跑

模擬裝置不會自己動，用 `--set` 假裝裝置已經在運轉（30.0 的 f32 是 `0x41F00000`，CDAB 下 `ir[0]` = `0x0000`、`ir[1]` = `0x41F0`）：

```powershell
modscript run inverter_test.mbs --sim --trace --set di[0]=ON --set ir[1]=0x41F0
```

確認 trace 裡送出的寫入只有 `coil[0]`、`hr[100]` 兩個位址，而且 finally 有把它們復歸。

## 範例 2：每分鐘記錄一次，直到按下結束鈕

### 要做的事

- 每 1 分鐘記錄溫度（`ir[0]`，0.1 °C 單位）與壓力（`ir[1]`，kPa）。
- 溫度超過 80 °C 時把警示燈（`coil[5]`）打開，低於 75 °C 才關掉。
- 按下結束鈕（`di[3]`）就結束；斷線時每 5 秒重連。

### script

```mbs
// 用途：溫度 / 壓力記錄器
let failures = 0
try {
    connect tcp "192.168.1.30:502" unit 1 timeout 2s
    let failures = 0
    loop {
        let temp = ir[0] / 10.0
        log "溫度 {temp} °C，壓力 {ir[1]} kPa"
        if temp > 80.0 {
            coil[5] = ON
        } else if temp < 75.0 {
            coil[5] = OFF
        }
        // 1 分鐘拆成 60 次 1 秒，才能即時發現結束鈕
        repeat 60 {
            if di[3] == ON {
                break
            }
            delay 1s
        }
        if di[3] == ON {
            log "收到結束訊號"
            break
        }
    }
} catch comm {
    let failures = failures + 1
    log "通訊中斷（第 {failures} 次）：{error_message}"
    delay 5s
    retry
}

finally {
    coil[5] = OFF
}
```

執行時加 `--log`，記錄就會寫進檔案：

```powershell
modscript run logger.mbs --log
```

## 更多範例

- [常用寫法](../../skills/modscript/references/cookbook.md)：連線、握手、ramp、多台 slave、bit 操作…
- [examples/](../../examples/)：`showcase.mbs` 一次展示所有語法，可以直接 `--sim` 跑

[← 上一頁：finally 與錯誤處理](05-Errors-and-Finally.md) ｜ [目錄](Home.md) ｜ [下一頁：常見錯誤 →](07-Pitfalls.md)
