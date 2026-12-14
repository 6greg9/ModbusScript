# 8. 多台裝置

[← 上一頁：常見錯誤](07-Pitfalls.md) ｜ [目錄](Home.md) ｜ [下一頁：副程式 →](09-Subroutines.md)

一支 script 可以同時連好幾台裝置，例如「PLC 下命令、電表讀功率、變頻器調頻率」。做法是在 `connect` 最後加上 `as 名稱`，之後的位址前面加上 `名稱.`：

```mbs
connect tcp "192.168.1.10:502" as plc
connect tcp "192.168.1.20:502" as meter

plc.coil[0] = ON
wait plc.di[0] == ON timeout 5s else fail "PLC 沒有回應"
log "功率 = {meter.ir[0]:f32} kW"

finally {
    plc.coil[0] = OFF
}
```

- 裝置名稱的規則和變數一樣（英文字母、數字、底線），而且**不能和變數同名**。
- 寫錯名稱會在執行前就被抓到（MS1117）。
- 位址的寫法完全一樣，只是多了前綴：`plc.hr[0..1]:f32`、`plc.hr[0].3`。

## 預設裝置

沒有 `as` 的 `connect` 是**預設裝置**，位址不加前綴就是對它讀寫，和以前的 script 一樣。預設裝置可以和有名稱的裝置一起用：

```mbs
connect tcp "192.168.1.10:502"                  // 預設裝置
connect tcp "192.168.1.20:502" as meter

hr[100] = meter.hr[0]                           // 從電表複製到預設裝置
```

如果每個 `connect` 都有 `as`，就沒有預設裝置，這時寫 `hr[0]` 會出現 MS1118，要改成 `名稱.hr[0]`。

## 同一條 RTU 匯流排

同一個 COM 埠上的多台裝置，各自 `connect` 一次，用不同的 `unit`。它們會**共用同一條連線**（序列埠只開一次），所以鮑率、parity、stopbits、timeout 要寫得一樣，只有 `unit` 可以不同（不一樣是 MS1119）：

```mbs
connect rtu "COM3" baud 19200 unit 3 as meter
connect rtu "COM3" baud 19200 unit 5 as inverter

inverter.hr[0] = 1500
log "電表 = {meter.ir[0]}，變頻器回報 = {inverter.ir[0]}"
```

> 比起用 `unit` 陳述句切來切去，替每台裝置取名字更不容易搞混。`unit` 陳述句只會改變**預設裝置**的 slave id。

## 一次做一件事

多台裝置不是平行執行：script 仍然一行一行依序跑，同一時間只有一個請求。`wait plc.di[0] == ON` 等待的時候，其他裝置不會被讀寫。

## 斷線與錯誤處理

錯誤的分類和以前一樣（`comm`、`modbus`…），`catch` 裡多了一個變數 `error_device`，是出錯的裝置名稱（預設裝置是空字串）：

```mbs
try {
    connect rtu "COM3" baud 19200 unit 3 timeout 500ms as meter
    connect rtu "COM3" baud 19200 unit 5 timeout 500ms as inverter
    loop {
        log "{meter.ir[0]} / {inverter.ir[0]}"
        delay 1s
    }
} catch comm {
    log "{error_device} 通訊失敗：{error_message}"
    delay 5s
    retry
}
```

共用連線的裝置會一起斷線：其中一台遇到 MS3103（斷線），之後每台都是 MS3104，要各自重新 `connect … as 名稱`。上面的寫法把兩個 `connect` 都放在 `try` 開頭，`retry` 時兩台都會重連。

## 用模擬裝置試跑

`--sim` 時每台裝置（端點 + unit）各有自己的記憶體。`--set` 加上名稱就能給某台裝置初始值：

```powershell
modscript run pump.mbs --sim --trace --set plc.di[0]=ON --set meter.ir[0]=1200
```

`--trace` 會在封包前面標出裝置：`TX [meter] 00 01 …`。

完整的範例見 [examples/multi_device.mbs](../../examples/multi_device.mbs)：PLC 走 TCP，電表與變頻器共用一條 RS-485 匯流排。

[← 上一頁：常見錯誤](07-Pitfalls.md) ｜ [目錄](Home.md) ｜ [下一頁：副程式 →](09-Subroutines.md)
