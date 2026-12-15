# 9. 副程式

[← 上一頁：多台裝置](08-Multiple-Devices.md) ｜ [目錄](Home.md)

同一段操作要做好幾次，或是要對好幾台裝置各做一次，就把它寫成**副程式**（`sub`），之後用名稱呼叫：

```mbs
connect rtu "COM3" baud 19200 unit 3 as inv1
connect rtu "COM3" baud 19200 unit 5 as inv2

sub start_inverter(dev, hz) {
    dev.hr[0] = hz * 100                        // 設定頻率（0.01 Hz）
    dev.coil[0] = ON                            // 啟動
    expect dev.coil[0] == ON else fail "變頻器沒有收到啟動命令"
}

start_inverter(inv1, 15)
start_inverter(inv2, 20)

finally {
    inv1.coil[0] = OFF
    inv2.coil[0] = OFF
}
```

- `sub 名稱(參數, …) { }` 定義副程式。只能寫在檔案**最上層**，不能放在 `if`、迴圈或 `finally` 裡。
- 定義的位置不限：可以先呼叫、在檔案後面才定義（像 G-code 把副程式放在主程式後面）。
- 呼叫時寫 `名稱(引數, …)`，**單獨一行**。

## 裝置當參數

上面的 `dev` 在副程式裡被當成前綴（`dev.hr[0]`），所以它是**裝置參數**：呼叫時要傳 `connect … as` 取的名稱（`inv1`、`inv2`）。不需要另外標示，用法決定它是不是裝置。

裝置參數只能當前綴用，不能當成數字或字串（例如 `log "{dev}"` 會出錯）。要在訊息裡顯示是哪一台，再傳一個字串參數。

## 回傳值

`return 值` 把結果帶回呼叫端，呼叫時寫在 `let`（或 `x =`）的右邊：

```mbs
connect tcp "192.168.1.10:502"

sub average(addr, n) {
    let sum = 0
    repeat n {
        sum = sum + ir[addr]
        delay 100ms
    }
    return sum / n
}

let a = average(10, 5)
expect a < 900 else fail "平均值 {a} 太高"
```

呼叫**只能**單獨一行，或寫在 `let x = …` / `x = …` 的整個右邊。`if average(10, 5) > 900`、`hr[0] = average(10, 5)` 都不行（MS1121）：先 `let`，再用那個變數。這樣每一次呼叫都是獨立的一行，單步、trace 才對得上。

## 副程式看不到主程式的變數

副程式只看得到自己的參數和自己 `let` 的變數。主程式的變數要用，就當參數傳進去：

```mbs
// expect: MS1101
connect tcp "192.168.1.10:502"
let limit = 900

sub check(addr) {
    expect ir[addr] < limit                     // 錯：看不到 limit
}

check(0)
```

改成 `sub check(addr, limit)`，呼叫時寫 `check(0, limit)`。

這是故意的：副程式裡的 `let i = 0` 一定是副程式自己的變數，不會不小心改到主程式的迴圈計數。

固定不變的值不用每次傳：寫成 `const`，副程式裡直接用：

```mbs
const LIMIT = 900
connect tcp "192.168.1.10:502"

sub check(addr) {
    expect ir[addr] < LIMIT                     // 常數看得到
}

check(0)
```

## 其他規則

- 不能遞迴（副程式呼叫自己，MS1124）。
- 副程式裡不能 `connect`、`option`、`unit`：它們會影響副程式外面（MS1125）。連線寫在主程式。
- `break`、`continue` 只能跳出副程式**自己的**迴圈；要提早離開副程式用 `return`。
- 副程式裡的錯誤會傳回呼叫端，外面的 `try` / `catch` 攔得到。錯誤訊息會附上「呼叫路徑」，告訴你是從哪一行呼叫進去的。
- `finally` 也可以呼叫副程式，但那個副程式一樣不能有 `loop`、`while`、沒有 timeout 的 `wait`。

## 單步與 trace

- GUI：**F10 單步**時，呼叫那一行會整個執行完才停；要進到副程式裡用 **F11 進入**，在副程式裡按 **Shift+F11 跳出**。副程式內的斷點每次呼叫都會停。
- `--trace`：副程式內的行會依呼叫深度縮排，看得出是誰呼叫的：

```text
[  0.026s] L14  start_inverter(inv1, 15)
[  0.028s] L5     dev.hr[0] = hz * 100
            TX [inv1] 00 01 00 00 00 06 03 06 00 00 05 DC
```

完整的範例見 [examples/subroutines.mbs](../../examples/subroutines.mbs)。

比較完整的案例是 [examples/production_test.mbs](../../examples/production_test.mbs)：產線出廠測試，同一套測試對三台溫控器各跑一次。
- `check_point` 測一個設定點，`test_unit` 呼叫它三次，`run_one` 再呼叫 `test_unit` 並把結果寫給測試站的 PLC，共三層呼叫。
- `test_unit` 用自己的 `try` / `catch` 攔下錯誤並 `return 0`，一台不通過不會中斷其他台；最後統計通過幾台。
- 用模擬裝置試跑，加上 `--set tc2.ir[0]=0x7FFF` 可以看到第 2 台不通過時的輸出（含呼叫路徑）：

```powershell
modscript run examples/production_test.mbs --sim --set tc2.ir[0]=0x7FFF
```

[← 上一頁：多台裝置](08-Multiple-Devices.md) ｜ [目錄](Home.md)
