# 常用寫法

每個範例都是完整、可通過 `modscript check` 的 script（由測試驗證）。位址與數值只是示意，實際要依使用者提供的暫存器表。

## 連線

```mbs
// Modbus TCP：IP、port（預設 502）、slave id、單次交易逾時
connect tcp "192.168.1.10:502" unit 1 timeout 1s
log "connected"
```

```mbs
// Modbus RTU：COM 埠、鮑率、同位、停止位元
connect rtu "COM3" baud 19200 parity E stopbits 1 unit 5 timeout 500ms
log "connected"
```

## 讀一組值並記錄

```mbs
connect tcp "192.168.1.10:502"
option byteorder = CDAB             // 這台裝置的 32 位元是低字在前

log "狀態字 = {hr[0]}"
log "溫度 = {ir[10]:f32} °C"
log "累計 = {ir[20]:u32}"
log "警報 bit 0–3 = {hr[1].0} {hr[1].1} {hr[1].2} {hr[1].3}"
log "前 8 個 DI = {di[0..7]}"
```

## 依手冊的 4xxxx 編號（1-based）

```mbs
connect tcp "192.168.1.10:502"
option addressing = one_based       // 從這行起 hr[1] 代表手冊上的 40001

hr[1] = 100                         // 40001
log "40010 = {hr[10]}"
```

## 寫入設定值並確認

```mbs
connect tcp "192.168.1.10:502"

hr[200] = 1500                                  // 設定值
expect hr[200] == 1500 else fail "設定值寫入後讀回 {hr[200]}"
```

## 啟動 → 等待回應 → 一定要復歸

```mbs
connect tcp "192.168.1.10:502"
option wait_every = 50ms

coil[0] = ON                                    // 啟動命令
wait di[0] == ON timeout 5s else fail "5 秒內沒有進入運轉"
log "運轉中"

delay 10s
expect ir[5] == 0 else fail "異常代碼 {ir[5]}"

finally {
    coil[0] = OFF                               // 無論成功、失敗或被停止都會關掉
}
```

## 等待數值進入範圍

同一次輪詢內 `ir[0]:f32` 只讀一次，兩個比較用的是同一個值。

```mbs
connect tcp "192.168.1.10:502"
wait ir[0]:f32 >= 49.5 and ir[0]:f32 <= 50.5 every 200ms timeout 30s else fail "頻率沒有穩定在 50 Hz（最後 {ir[0]:f32}）"
log "頻率穩定"
```

## 緩慢調整設定值（ramp）

```mbs
connect tcp "192.168.1.10:502"

repeat 11 as i {
    hr[100] = i * 100                           // 0, 100, ..., 1000
    delay 500ms
}
log "ramp 完成"

finally {
    hr[100] = 0
}
```

## 測試流程（多個檢查點）

```mbs
connect tcp "192.168.1.10:502"

log "1. 檢查待機狀態"
expect hr[0] == 0 else fail "狀態字應為 0，實際 {hr[0]}"
expect di[0] == OFF else fail "門應該是關的"

log "2. 送出測試命令"
hr[10] = 1
wait hr[11] == 1 timeout 3s else fail "沒有收到 ACK"

log "3. 檢查結果"
expect ir[0]:f32 > 20.0 else fail "輸出過低：{ir[0]:f32}"
log "全部通過"

finally {
    hr[10] = 0
}
```

## 監看迴圈（直到條件成立或使用者停止）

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

## 長時間監看，斷線自動重連

`connect` 放在 `try` 開頭，斷線、拔線、連不上都會進 `catch comm`，等 5 秒後 `retry` 重連。連續失敗太多次就 `fail` 放棄。

```mbs
let failures = 0
try {
    connect tcp "192.168.1.10:502" timeout 2s
    let failures = 0
    loop {
        log "壓力 = {ir[0]:f32} bar"
        delay 1s
    }
} catch comm {
    let failures = failures + 1
    log "通訊中斷（第 {failures} 次，{error_code}）：{error_message}"
    if failures >= 60 {
        fail "連續 60 次通訊失敗"
    }
    delay 5s
    retry
} catch {
    log "未預期的錯誤 {error_kind} {error_code}（第 {error_line} 行）：{error_message}"
    fail "停止執行"
}
```

## 有時間上限的條件迴圈

```mbs
connect tcp "192.168.1.10:502"

let count = 0
while hr[50] != 0 timeout 20s {
    let count = count + 1
    delay 200ms
}
log "等了 {count} 次"
```

## 同一條 RTU 匯流排上的多台裝置

```mbs
connect rtu "COM3" baud 9600 unit 1

repeat 3 as n {
    unit n + 1                                  // 切換 slave 1、2、3
    log "slave {n + 1} 狀態 = {hr[0]}"
    delay 100ms
}
```

## 同時操作多台裝置（`as`）

每台裝置取一個名稱，位址加上前綴。同一個 COM 埠的裝置共用一條連線（設定要一致，只有 `unit` 不同）。

```mbs
connect tcp "192.168.1.10:502" timeout 2s as plc
connect rtu "COM3" baud 19200 unit 3 as meter
connect rtu "COM3" baud 19200 unit 5 as inverter

inverter.hr[0] = 1500                           // 設定頻率
inverter.coil[0] = ON                           // 啟動
wait inverter.di[0] == ON timeout 5s else fail "變頻器沒有啟動"
plc.hr[100]:f32 = meter.ir[0]:f32                // 把電表功率轉給 PLC
finally {
    inverter.coil[0] = OFF
}
```

## 多台裝置各自重連

共用一條匯流排的裝置會一起斷線（MS3103 之後都是 MS3104），每台要用自己的 `connect … as 名稱` 重新連線。`error_device` 是出錯的裝置。

```mbs
try {
    connect rtu "COM3" baud 19200 unit 3 timeout 500ms as meter
    connect rtu "COM3" baud 19200 unit 5 timeout 500ms as inverter
    loop {
        log "{meter.ir[0]} {inverter.ir[0]}"
        delay 1s
    }
} catch comm {
    log "通訊失敗（{error_device}）：{error_code} {error_message}"
    delay 5s
    retry
}
```

## 對多台裝置做同一套流程（副程式）

參數在副程式內當成前綴（`dev.hr[0]`）就是裝置參數，呼叫時傳 `connect … as` 的名稱。副程式看不到主程式的變數，要用的值當參數傳進去。

```mbs
connect rtu "COM3" baud 19200 unit 3 timeout 500ms as inv1
connect rtu "COM3" baud 19200 unit 5 timeout 500ms as inv2

sub ramp_to(dev, target, step) {
    let v = dev.hr[0]
    while v != target timeout 30s {
        if v < target {
            let v = v + step
            if v > target {
                let v = target
            }
        } else {
            let v = v - step
            if v < target {
                let v = target
            }
        }
        dev.hr[0] = v
        delay 200ms
    }
}

ramp_to(inv1, 1500, 100)
ramp_to(inv2, 1200, 100)
```

## 量測一個值並帶回（`return`）

呼叫要寫在 `let` 的右邊，不能直接放進 `if` / `expect`。

```mbs
connect tcp "192.168.1.10:502"

sub average(addr, n) {
    let sum = 0
    repeat n {
        let sum = sum + ir[addr]
        delay 100ms
    }
    return sum / n
}

let a = average(10, 5)
expect a < 900 else fail "平均值 {a} 超過上限"
```

## 掃描時跳過未啟用的通道（`continue`）

```mbs
connect tcp "192.168.1.10:502"

repeat 16 as ch {
    if hr[300 + ch].0 == OFF {
        continue                                // 未啟用
    }
    expect ir[ch] < 1000 else fail "通道 {ch} 超過上限"
}
```

## 讀取型號字串並比對（ASCII）

每個暫存器放 2 個字元。讀出來亂掉（例如 `BAC21`）時改 `option ascii_order = BA`；出現一串 `\xNN` 表示不是 ASCII（可能是 Big5 中文）。

```mbs
connect tcp "192.168.1.10:502"

let model = hr[100..104]:ascii
log "型號 {model}"
expect model == "ABC12" else fail "型號不符：{model}"
```

## 32 位元 / 浮點數與 byteorder

```mbs
connect tcp "192.168.1.10:502"
option byteorder = CDAB

hr[20]:f32 = 12.5                               // 2 個暫存器
hr[22]:i32 = -100000
hr[24]:u32 = 4000000000
hr[30]:f64 = 0.001                              // 4 個暫存器
log "{hr[20]:f32} {hr[22]:i32} {hr[24]:u32} {hr[30]:f64}"
log "原始暫存器 {hr[20..21]}"                  // 檢查順序用
```

## bit 操作

```mbs
connect tcp "192.168.1.10:502"

hr[0].3 = ON                                    // 只改 bit 3（先讀再寫）
hr[1] = hr[1] | 0x0010                          // 一次設好 bit 4（同一行只讀一次）
hr[2] = hr[2] & (~0x0001 & 0xFFFF)              // 清 bit 0；~ 是 64 位元，要遮回 16 位元
let n = 5
log "bit {n} = {(hr[3] >> n) & 1}"              // bit 索引是變數時用位移
```

## 量測回應時間（`elapsed`）

```mbs
connect tcp "192.168.1.10:502"

coil[0] = ON                                    // 啟動命令
let t0 = elapsed
wait di[0] == ON timeout 5s else fail "5 秒內沒有回應"
let dt = elapsed - t0
log "回應時間 {dt}"
hr[200] = dt / 1ms                              // 毫秒數寫給 PLC（時間不能直接寫入）
expect dt < 2s else fail "回應太慢：{dt}"
```

## 等數值穩定一段時間（`wait … for`）

```mbs
connect tcp "192.168.1.10:502"

// 壓力要連續 10 秒都在範圍內；中途掉出範圍就重新計時
wait ir[0] >= 480 and ir[0] <= 520 for 10s every 500ms timeout 2m else fail "壓力沒有穩定"
log "壓力穩定"
```

## 每隔一段時間做一次（週期）

`delay` 加上讀寫的時間會讓迴圈每圈都晚一點；用 `elapsed` 判斷時間到了沒有，就不會越跑越慢：

```mbs
connect tcp "192.168.1.10:502"

let last = elapsed
loop {
    let v = ir[0]                               // 每秒讀一次
    if elapsed - last >= 1m {                   // 每分鐘寫一次彙總
        hr[300] = v
        let last = last + 1m
    }
    delay 1s
}
```

## 脈衝（pulse）

```mbs
connect tcp "192.168.1.10:502"

coil[4] = ON
delay 200ms
coil[4] = OFF
```

## 裝置只支援 FC16

```mbs
connect tcp "192.168.1.10:502"
option write_mode = fc16                        // 單一暫存器寫入也改用 FC16

hr[0] = 1
```
