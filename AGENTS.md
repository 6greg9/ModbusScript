# AGENTS.md

給 AI 編碼 agent 的專案說明（Codex、Cursor、GitHub Copilot、Gemini CLI、Claude Code 等）。人類讀者請看 [README.md](README.md)。

## 這是什麼

ModScript：操作 Modbus 裝置的腳本語言（`.mbs`）與執行器，C# / .NET 10。

- **要寫或修改 `.mbs` script、解讀 MSxxxx 診斷、使用 `modscript` CLI**：讀 [skills/modscript/SKILL.md](skills/modscript/SKILL.md)（Agent Skills 格式，含完整語言參考）。重點：沒有使用者明確同意，不要對真實裝置執行 script；用 `--sim` 試跑。
- **要修改語言、執行器、CLI 或 GUI 的程式碼**：繼續看下面。

## 規格與決策

- [SPEC.md](SPEC.md) 是唯一的規格來源。
- 偏離或補充規格時，先在 [docs/decisions.md](docs/decisions.md) 新增一條 `D-xxx`，不要默默偏離。
- 語言行為改變時，同步更新 `skills/modscript/references/`（文件中的 ` ```mbs ` 範例有測試會檢查：靜態檢查、格式，並用模擬裝置實際執行，不能有 script 錯誤）。

## 建置與測試

需要 .NET SDK 10 以上與 Java（ANTLR 在 build 時產生 parser）。GUI 使用 Avalonia UI，GUI 測試以 Avalonia Headless 執行。

```powershell
dotnet build ModScript.slnx
dotnet test ModScript.slnx
```

- 改完一定要跑全部測試；新功能與修正都要有測試。
- examples 的 golden trace（`examples/expected/*.trace`）要更新時：`$env:MODSCRIPT_UPDATE_GOLDEN = "1"; dotnet test tests/ModScript.Runtime.Tests --filter Golden`，然後**逐行檢查**產生的內容再提交。
- GUI 版面檢查（不需要互動）：
  ```powershell
  dotnet run --project src/ModScript.Ui -- --snapshot out.png --open examples/basic_io.mbs --sim --run --theme dark
  ```

## 專案結構

| 路徑 | 內容 | 規則 |
|---|---|---|
| `src/ModScript.Language` | ANTLR 文法（`Grammar/ModScript.g4`）、AST、AstBuilder、Analyzer、Diagnostic | 不可引用 ANTLR 以外的套件；AST 不可暴露 ANTLR 型別 |
| `src/ModScript.Runtime` | Interpreter、ExecutionControl、事件、RegisterCodec、NModbus / Fake transport | 所有 I/O 與等待都接受 CancellationToken |
| `src/ModScript.Cli` | `modscript check / run / fmt` | 結束代碼 0/1/2/3/4 固定 |
| `src/ModScript.Ui.Core` | GUI 的 service 層與彙整模型 | 不可依賴桌面 UI 框架；業務邏輯放這裡 |
| `src/ModScript.Ui` | Avalonia UI：ViewModel、View、AvaloniaEdit、DI；主要區域用 Dock 停靠版面（`Docking/`、`Views/Panes/`，D-054） | CommunityToolkit.Mvvm 管屬性與簡單命令，ReactiveUI 管執行命令與事件流；顏色一律 `DynamicResource`；不要加 `Dock.Model.ReactiveUI`（ReactiveUI 版本衝突） |
| `tests/` | xUnit | GUI 測試用 `TestSupport.OnDispatcher` 在 Avalonia Headless 的 UI 執行緒上跑；面板裡的控制項用 `TestSupport.Find<T>` 找（不是 `window.FindControl`） |
| `skills/modscript/` | 給 agent 的 ModScript skill | `.claude/skills/modscript/` 只是入口 stub |
| `docs/wiki/` | 給人看的入門教學 | ` ```mbs ` 範例和 skill 文件一樣有測試檢查；語言行為改變時一起更新 |
| `examples/` | 範例腳本 | 全部必須通過 `check`，且是 `fmt` 後的樣子 |

## 慣例

- 文件、註解、錯誤訊息使用繁體中文；識別字使用英文。
- `.mbs` 檔（examples、文件中的 ` ```mbs ` 範例）一律是 `modscript fmt` 後的樣子，有測試檢查。改了 formatter 規則就要重新格式化它們。
- 診斷代碼：語法 / 靜態檢查 MS1xxx–MS2xxx（`DiagnosticCodes`），執行期 MS3xxx（`RuntimeCodes`）。新增代碼要同步更新 `skills/modscript/references/diagnostics.md`。
- 不要提交 `bin/`、`obj/`；commit 或 push 前先確認使用者有要求。
