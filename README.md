# ModScript

操作 Modbus 裝置的腳本語言與執行器：逐行執行、可單步、可下斷點、可隨時停止，每一行都看得到它產生的 Modbus 封包。

規格見 [SPEC.md](SPEC.md)，實作決策見 [docs/decisions.md](docs/decisions.md)。

```
connect tcp "192.168.1.10:502" unit 1 timeout 1s
option byteorder = CDAB

hr[100] = 1234
wait hr[100].3 == 1 every 100ms timeout 5s else fail "start bit 沒起來"
log "speed = {ir[10]:i32}"

finally {
    coil[0] = OFF
}
```

## 建置與測試

需要 .NET 10 SDK 與 Java（ANTLR 在 build 時產生 parser）。

```powershell
dotnet build
dotnet test
```

## CLI

```powershell
dotnet run --project src/ModScript.Cli -- check examples/basic_io.mbs
dotnet run --project src/ModScript.Cli -- run examples/basic_io.mbs --trace
```

```
[  0.012s] L4   coil[0] = ON
            TX 00 01 00 00 00 06 01 05 00 00 FF 00
            RX 00 01 00 00 00 06 01 05 00 00 FF 00  (3 ms)
```

- Ctrl+C 停止（會執行 `finally`），再按一次強制結束。
- 結束代碼：0 完成、1 失敗、2 已停止、3 靜態檢查錯誤、4 參數或檔案錯誤。

## GUI

```powershell
dotnet run --project src/ModScript.Ui
```

![執行中](docs/images/gui-running.png)

- 逐行高亮：執行中（黃）、等待（橘）、完成（綠）、失敗（紅）；迴圈行顯示目前圈數。
- 點行號左側設定斷點（或 F9）；F5 執行 / 繼續、F10 單步、F6 暫停、Shift+F5 停止。
- 封包面板依行號分組，`wait` 的輪詢收合成「×N，最後值」，雙擊跳到該行。
- 打字時即時靜態檢查（波浪底線 + 「問題」分頁）。
- 勾選「模擬裝置」可以在沒有 PLC 時用記憶體內的假裝置試跑。
- 深色模式：工具列右側切換「跟隨系統 / 淺色 / 深色」，選擇會記在 `%AppData%\ModScript\settings.json`。

![wait 等待中](docs/images/gui-wait.png)

![深色模式，停在斷點](docs/images/gui-dark.png)

## 專案結構

| 專案 | 內容 |
|---|---|
| `src/ModScript.Language` | ANTLR 文法、AST、AstBuilder、Analyzer（不依賴 Modbus 套件） |
| `src/ModScript.Runtime` | Interpreter、ExecutionControl、事件、RegisterCodec、NModbus / Fake transport |
| `src/ModScript.Cli` | `modscript check` / `run` |
| `src/ModScript.Ui.Core` | GUI 的 service 層與彙整模型（執行、檢查、檔案、封包分組、行狀態），不依賴 WPF |
| `src/ModScript.Ui` | WPF GUI：ViewModel（CommunityToolkit.Mvvm + ReactiveUI）、AvalonEdit 編輯器、DI 組裝 |
| `tests/` | xUnit 測試（parser、analyzer、runtime、NModbus 整合、CLI、golden、GUI service 與 ViewModel） |
| `examples/` | 範例腳本；`examples/expected/` 為 golden trace |
