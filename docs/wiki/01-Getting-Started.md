# 1. 快速開始

[← 目錄](Home.md) ｜ [下一頁：位址與資料型別 →](02-Addresses-and-Types.md)

## 準備工具

需要 .NET SDK 10 以上與 Java（建置時用 ANTLR 產生 parser）。在專案根目錄：

```powershell
dotnet build src/ModScript.Cli -c Release
```

之後命令列工具在 `src/ModScript.Cli/bin/Release/net10.0/modscript.exe`。不想先 build 也可以直接：

```powershell
dotnet run --project src/ModScript.Cli -- check hello.mbs
```

以下用 `modscript` 代表上面任一種寫法。

## 第一支 script

建立 `hello.mbs`（UTF-8）：

```mbs
// 我的第一支 ModScript
connect tcp "192.168.1.10:502" unit 1 timeout 1s

hr[100] = 1234                      // 寫入保持暫存器 100
log "hr[100] 現在是 {hr[100]}"      // 讀回來並印出
```

逐行說明：

| 行 | 做了什麼 |
|---|---|
| `// ...` | 註解，`//` 或 `#` 到行尾 |
| `connect tcp ...` | 連到 IP 192.168.1.10、port 502、slave id（unit）1；每筆交易最多等 1 秒 |
| `hr[100] = 1234` | 對保持暫存器 100 寫入 1234（送出 FC06） |
| `log "..."` | 印出訊息；`{hr[100]}` 會讀暫存器 100（送出 FC03）並把值放進字串 |

## 三個步驟：格式化 → 檢查 → 模擬試跑

```powershell
modscript fmt hello.mbs --write
```

```powershell
modscript check hello.mbs
```

```powershell
modscript run hello.mbs --sim --trace
```

- `fmt --write`：整理縮排與空白。
- `check`：只檢查語法與常見錯誤，**不會連線**。有錯會告訴你行號與代碼（例如 `MS1109`）。
- `run --sim`：用**記憶體內的模擬裝置**執行，不會碰到真實設備。所有位址一開始是 0 / OFF，寫進去的值會保留。
- `--trace`：印出每一行與它送出 / 收到的封包：

```text
（模擬裝置：不會連線到真實設備，所有位址初始為 0 / OFF）
[  0.009s] L2   connect tcp "192.168.1.10:502" unit 1 timeout 1s
[  0.020s] L4   hr[100] = 1234
            TX 00 01 00 00 00 06 01 06 00 64 04 D2
            RX 00 01 00 00 00 06 01 06 00 64 04 D2  (2 ms)
[  0.040s] L5   log "hr[100] 現在是 {hr[100]}"
            TX 00 02 00 00 00 06 01 03 00 64 00 01
            RX 00 02 00 00 00 05 01 03 02 04 D2  (1 ms)
            LOG hr[100] 現在是 1234
完成
```

`TX` 是送出的封包、`RX` 是收到的回應：`06` 是寫單一暫存器的功能碼，`00 64` 是位址 100，`04 D2` 是 1234。

### 讓模擬裝置「回應」

模擬裝置不會自己改變狀態。如果 script 在等某個輸入，可以用 `--set` 先給好值：

```powershell
modscript run hello.mbs --sim --set di[0]=ON --set hr[11]=1
```

## 對真實裝置執行

確認位址、數值都沒問題後，拿掉 `--sim`：

```powershell
modscript run hello.mbs --trace
```

- 按 **Ctrl+C** 停止（會執行 `finally`），再按一次強制結束。
- 結束代碼：`0` 完成、`1` 失敗、`2` 被停止、`3` 靜態檢查有錯、`4` 參數或檔案錯誤。
- 加 `--log` 會把執行過程寫進 `logs\` 資料夾的檔案。

## 用 GUI

```powershell
dotnet run --project src/ModScript.Ui
```

- 執行中的行會高亮：黃色執行中、橘色等待中、綠色完成、紅色失敗。
- **F5** 執行 / 繼續、**F10** 單步、**F9** 斷點、**F6** 暫停、**Shift+F5** 停止。
- 勾選「模擬裝置」就等於 `--sim`。
- 打字時會即時檢查（波浪底線），**Ctrl+Space** 叫出自動完成，**Ctrl+Shift+F** 格式化。

[← 目錄](Home.md) ｜ [下一頁：位址與資料型別 →](02-Addresses-and-Types.md)
