# ModScript

操作 Modbus 裝置的腳本語言與執行器：逐行執行、可單步、可下斷點、可隨時停止，每一行都看得到它產生的 Modbus 封包。

第一次使用請看[入門教學 wiki](docs/wiki/Home.md)。規格見 [SPEC.md](SPEC.md)，實作決策見 [docs/decisions.md](docs/decisions.md)。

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

需要 .NET SDK 10 以上與 Java（ANTLR 在 build 時產生 parser）。

```sh
dotnet build ModScript.slnx
dotnet test ModScript.slnx
```

## CLI

```powershell
dotnet run --project src/ModScript.Cli -- check examples/basic_io.mbs
dotnet run --project src/ModScript.Cli -- run examples/basic_io.mbs --trace
dotnet run --project src/ModScript.Cli -- run examples/showcase.mbs --sim   # 不需要設備，展示所有語法（含 try / catch / retry）
dotnet run --project src/ModScript.Cli -- run examples/ascii_strings.mbs --sim --trace   # :ascii 字串的讀寫、位元組順序與錯誤
dotnet run --project src/ModScript.Cli -- run examples/reconnect_monitor.mbs --log   # 長時間監看：無窮迴圈 + 斷線自動重連（改成你的裝置位址）
dotnet run --project src/ModScript.Cli -- run examples/multi_device.mbs --sim --trace --set meter.ir[0]=0x4348   # 多台裝置（connect … as）、共用 RS-485 匯流排、continue
dotnet run --project src/ModScript.Cli -- run examples/subroutines.mbs --sim --trace   # 副程式：同一套流程對多台裝置各做一次、return 帶回量測值
dotnet run --project src/ModScript.Cli -- run examples/production_test.mbs --sim --set tc2.ir[0]=0x7FFF   # 副程式案例：三台溫控器的出廠測試（拿掉 --set 就全部通過）
dotnet run --project src/ModScript.Cli -- run examples/leak_test.mbs --sim --trace --set ir[0]=5000   # 保壓測試：elapsed 量時間、wait … for 等壓力穩定
```

```
[  0.012s] L4   coil[0] = ON
            TX 00 01 00 00 00 06 01 05 00 00 FF 00
            RX 00 01 00 00 00 06 01 05 00 00 FF 00  (3 ms)
```

- Ctrl+C 停止（會執行 `finally`），再按一次強制結束。
- 結束代碼：0 完成、1 失敗、2 已停止、3 靜態檢查錯誤、4 參數或檔案錯誤。
- `check --json`：診斷以 JSON 輸出（給工具與 AI agent 解析）。
- `run --sim [--set hr[10]=1234 ...]`：用記憶體內的模擬裝置試跑，不連線到真實設備。
- `fmt <檔案>... [--write | --check]`：格式化（GUI 為 Ctrl+Shift+F）；`--check` 適合放進 CI。

完整說明見 [skills/modscript/references/cli.md](skills/modscript/references/cli.md)。

## 給 AI Agent

專案內附一份 [Agent Skills](https://agentskills.io) 格式的 skill，讓 AI agent 能正確撰寫、檢查與試跑 ModScript：

| 檔案 | 用途 |
|---|---|
| [skills/modscript/SKILL.md](skills/modscript/SKILL.md) | 安全規則、工作流程、速查表、常見錯誤 |
| [skills/modscript/references/](skills/modscript/references/) | 語言參考、常用寫法、診斷代碼、CLI |
| [AGENTS.md](AGENTS.md) | 給編碼 agent 的專案說明（Codex、Cursor、Copilot 等會讀） |
| [CLAUDE.md](CLAUDE.md) | Claude Code 的入口（引用 AGENTS.md） |
| [.claude/skills/modscript/](.claude/skills/modscript/SKILL.md) | 讓 Claude Code 在這個專案裡自動發現 skill |
| [llms.txt](llms.txt) | 文件索引 |

文件中的 ` ```mbs ` 範例都有測試檢查，語言行為改變時測試會提醒同步更新文件。

## GUI

桌面介面採用 Avalonia UI，支援 Windows、Linux 與 macOS。

```sh
dotnet run --project src/ModScript.Ui
```

![模擬執行完成](docs/images/gui-running.png)

- 逐行高亮：執行中（黃）、等待（橘）、完成（綠）、失敗（紅）；迴圈行顯示目前圈數。跑完後只留下失敗（紅）與停止（灰）的行，編輯或下次執行時清掉。
- 編輯器標題列的「跟隨執行」（預設勾選）：執行時自動捲動到目前執行的行；取消後行高亮照常移動但不捲動，重新勾選時立即捲到目前的行；選擇會記在 `settings.json`。旁邊的「已執行」取消時不畫已完成行的綠色（同樣會記住）。
- 點行號左側設定斷點（或 F9）；F5 執行 / 繼續、F10 單步（呼叫副程式那一行整個執行完才停）、F11 進入副程式、Shift+F11 跳出副程式、F6 暫停、Shift+F5 停止。
- 編輯器佔滿上方寬度，下方分頁「輸出 · 封包 · 問題」；可以拖曳分隔線調整上下大小。封包依行號分組，`wait` 的輪詢收合成「×N，最後值」，雙擊跳到該行；切到分頁時捲到最新一筆。
- 複製：編輯器右鍵有剪下 / 複製 / 貼上 / 全選 / 切換斷點（執行中只能複製）。輸出、封包、問題可以多選（Ctrl / Shift + 點選、Ctrl+A），Ctrl+C 或右鍵「複製」複製選取的項目，「全部複製」複製整個清單；封包會連同收合的輪詢封包一起複製，問題的格式和 CLI 相同。
- 摺疊：用註解 `#region 名稱` / `#endregion`（或 `// #region`、`// #endregion`）包住一段，行號右邊出現摺疊符號，點一下摺起來，只留下區段名稱；可以巢狀。跳到藏起來的行（問題、輸出、封包雙擊）或停在裡面的斷點時自動展開；摺起來的區段裡有斷點時畫空心圓，有錯誤時區段名稱底下畫波浪線，執行到裡面時行高亮與箭頭畫在摺起來的那一行。
- 打 `{` 自動補上 `}`，游標留在中間；在 `{}` 中間按 Enter 會展開成三行並縮排。再打 `}` 會跳過自動補上的那個，Backspace 會一起刪掉；字串（插值）與註解裡不補。
- 打字時即時靜態檢查（波浪底線 + 「問題」分頁）。
- 自動完成：打字時依位置列出關鍵字、變數、型別、`catch` 類別、option 值等，附說明；Tab 確認、Esc 關閉，Ctrl+Space 手動叫出。
- 勾選「模擬裝置」可以在沒有 PLC 時用記憶體內的假裝置試跑。
- 深色模式：工具列右側切換「跟隨系統 / 淺色 / 深色」，選擇會記在執行檔旁的 `settings.json`。
- log 檔：勾選「寫入 log」（預設開啟）時，每次執行把輸出寫進執行檔旁 `logs\` 的檔案（10 MB 或跨日換新檔，保留 30 天）；「含封包」另外寫 TX/RX。輸出面板的「匯出」可以把目前的內容存成檔案。CLI 用 `--log`、`--log=路徑`、`--log-trace`。

![wait 等待中](docs/images/gui-wait.png)

![深色模式，停在斷點](docs/images/gui-dark.png)

## 專案結構

| 專案 | 內容 |
|---|---|
| `src/ModScript.Language` | ANTLR 文法、AST、AstBuilder、Analyzer（不依賴 Modbus 套件） |
| `src/ModScript.Runtime` | Interpreter、ExecutionControl、事件、RegisterCodec、NModbus / Fake transport |
| `src/ModScript.Cli` | `modscript check` / `run` |
| `src/ModScript.Ui.Core` | GUI 的 service 層與彙整模型（執行、檢查、檔案、封包分組、行狀態），獨立於桌面 UI 框架 |
| `src/ModScript.Ui` | Avalonia UI：ViewModel（CommunityToolkit.Mvvm + ReactiveUI）、AvaloniaEdit 編輯器、DI 組裝 |
| `tests/` | xUnit 測試（parser、analyzer、runtime、NModbus 整合、CLI、golden、GUI service、ViewModel 與 Avalonia Headless） |
| `examples/` | 範例腳本；`examples/expected/` 為 golden trace |

## 授權

[MIT License](LICENSE)
