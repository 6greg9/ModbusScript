# 實作決策紀錄

SPEC.md 是唯一的規格來源。以下記錄實作時遇到的矛盾、缺漏，以及採用的做法。
每一項都標示影響的里程碑與相關測試。

## 進度

| 里程碑 | 狀態 | 測試 |
|---|---|---|
| M1 Parser 與 AST | 完成 | `tests/ModScript.Language.Tests/ParserTests.cs` |
| M2 Analyzer | 完成 | `tests/ModScript.Language.Tests/AnalyzerTests.cs` |
| M3 Interpreter + FakeTransport | 完成 | `InterpreterTests.cs`、`ExecutionControlTests.cs`、`RegisterCodecTests.cs` |
| M4 真實傳輸 | 完成 | `NModbusIntegrationTests.cs` |
| M5 CLI | 完成 | `CliTests.cs`（含 examples golden test） |
| M6 GUI | 完成（WPF，見 D-029 起） | `tests/ModScript.Ui.Tests`（service、模型、ViewModel） |

---

## 文法與詞法

**D-001 `connOpt` 的值允許 ID（M1）**
規格 `connOpt : key=(...) literal`，但 `parity N|E|O` 的 `N`/`E`/`O` 會被切成 `ID`，不是 `literal`，照規格寫無法解析 4.4 自己的範例。
做法：`connOpt : key=('unit' | 'timeout' | ID) (literal | ID)`。值是否合法由 Analyzer 檢查（D-006）。

**D-002 新增 `interpolationExpr : expr EOF` 規則（M1）**
4.6 要求插值內容「以 `expr` 規則二次解析」。直接用 `expr` 無法偵測尾端多餘的 token（`{a b}` 會只解析 `a`）。新增一條只用於二次解析的入口規則，`script` 不會用到它。
二次解析的 lexer 起始行列直接設為插值在原始檔中的位置，所以錯誤行列不需要再換算。

**D-003 時間單位加上 `h`（M1、M3）**
4.2 只列出 `ms`、`s`、`m`，但 M3 完成條件要求「Stop 在 `delay 1h` 中」。兩者矛盾。
做法：`DURATION : DIGITS ('ms' | 's' | 'm' | 'h')`，`1h` = 1 小時。

**D-004 SourceSpan 的定義（M1）**
行、列皆為 **1-based**；`EndCol` 為最後一個字元的下一欄（exclusive）。複合陳述句（`if`、`repeat`…）的 span 涵蓋整個區塊；GUI 高亮使用 `StartLine`。

**D-005 字串跳脫與插值錯誤（M1）**
- 只支援 `\"`、`\\`、`\n`；其他跳脫（如 `\t`）為 MS1001。
- 單獨的 `}`、沒有關閉的 `{`、空的 `{}` 為 MS1001。
- 缺 `}` 時，除了 ANTLR 在 EOF 的錯誤之外，另外指出是哪一個 `{` 沒有關閉；此時 EOF 的錯誤會被省略，避免重複。
- 行首出現未知的 ID 時，訊息為「未知的陳述句或關鍵字 'xxx'」。

## 靜態檢查

**D-006 新增兩個檢查代碼（M2）**
規格第 7 節沒有涵蓋下列情況，新增代碼（皆為 Error）：

| 代碼 | 規則 |
|---|---|
| MS1112 | `connect` 選項無效：未知 key（如 tcp 用 `baud`）、重複、值不合法（unit 不在 1–247、parity 不是 N/E/O、stopbits 不是 1/2、TCP 位址格式錯誤） |
| MS1113 | `.bit` 與範圍 `[a..b]` 或 `:type` 並用 |

`connect ... timeout 3`（非時間）歸在 MS1109；`option wait_every = 100` 歸在 MS1110（它是 option 的值）。

**D-007 MS1105 也涵蓋常數位址超出範圍（M2）**
常數位址 < 0 或 > 65535（`one_based` 時為 < 1 或 > 65536）、或多暫存器型別超出 65535，皆回報 MS1105。`addressing` 的狀態依原始碼順序追蹤。

**D-008 變數範圍（M2、M3）**
- 區塊範圍（block scope）：`let` 在區塊內宣告的變數只在該區塊（含巢狀區塊）內可見。
- `let x = ...` 時若外層已有 `x`，則重新指定外層的 `x`（規格：「宣告或重新指定變數」）。
- `repeat ... as i` 的 `i` 屬於迴圈範圍，每次迭代重新指定。
- MS1101 依原始碼順序判定；MS2003 包含沒用到的 `as i`。
- 靜態型別推論只用於 MS1109：變數被指定成不同型別時視為未知，不報錯。

**D-009 MS2002 的範圍（M2）**
規格寫「迴圈內沒有任何會阻塞的陳述句 → 錯誤」，`repeat`、`while`、`loop` 都適用。
「會阻塞」包含：`delay`、`wait`、`connect`、任何寫入，以及任何陳述句（含巢狀 `if` 的條件與分支）中出現的位址讀取。`while` 的條件本身有讀取也算。

**D-010 String 型別的限制沒有靜態檢查**
規格 6.1 說 String 只能用於 `log`、`fail`、`connect`，但第 7 節沒有對應代碼。目前 `let s = "x"` 可執行，作為其他運算的運算元會在執行期以 MS3201 失敗。

## 執行期語意

**D-011 執行期錯誤代碼（M3）**
規格沒有定義執行期錯誤的代碼。使用 MS3xxx：

| 代碼 | 意義 |
|---|---|
| MS3001 | `fail` |
| MS3002 | `expect` 不成立（預設訊息「expect 條件不成立」） |
| MS3003 | `wait` 逾時（預設訊息含 timeout、輪詢次數、最後值） |
| MS3004 | `while` 逾時 |
| MS3101 | Modbus exception response（`ModbusDiagnostic` 帶 `FunctionCode`、`ExceptionCode`） |
| MS3102 | Modbus 逾時（`ModbusDiagnostic`，`ExceptionCode` 為 null） |
| MS3103 | 連線錯誤（連不上、斷線） |
| MS3104 | 尚未連線 |
| MS3201 | 型別錯誤 |
| MS3202 | 值超出範圍（不截斷） |
| MS3203 | 除以 0、整數溢位 |
| MS3204 | 位址錯誤 |
| MS3205 | 寫入唯讀空間 |
| MS3206 | 未宣告的變數 |
| MS3301 | finally 超時 |
| MS3999 | 內部錯誤 |

`ModbusDiagnostic` 繼承 `Diagnostic`，放在 Runtime（Language 不依賴 Modbus 概念）。

**D-012 運算規則的補充（M3）**
- `Int / Int` 為整數除法（向 0 截斷）；`%` 同 C#。
- 浮點除以 0 依 IEEE 754（得到 Infinity / NaN）；只有整數除以 0 是錯誤（規格只提整數）。
- `==` / `!=` 允許 Bool 與 Int 互比（`coil[0] == 1`），陣列逐元素比較。其他算術不允許 Bool。
- 條件判斷只接受 Bool 與 Int（Float 會 MS3201）。
- `<<`、`>>` 的位移量必須在 0–63。
- 整數型別（u16/i16/u32/i32）不接受 Float 值，即使是 `2.0`；f32/f64 接受 Int。
- Duration：可加減 Duration、乘除 Int/Float、與 Duration 比較；`delay`、`every`、`timeout` 不可為負。

**D-013 byteorder 的 64 位元延伸（M3）**
以兩個旗標定義：word 順序反轉（CDAB、DCBA）、word 內 byte 交換（BADC、DCBA）。
f64 的 CDAB 即四個 word 整個反轉。u16/i16 不受影響（規格：「32/64 位元型別」）。

**D-014 f32 讀取的十進位表示（M3）**
f32 讀回時轉成「該 float 的最短十進位表示」對應的 double，`hr[0]:f32 = 3.14` 讀回來 `log` 顯示 `3.14`、`== 3.14` 也成立，而不是 `3.140000104904175`。f64 不做轉換。

**D-015 讀取快取的細節（M3）**
- 快取鍵完全依規格 `(unit, 空間, 起始位址, 長度, 型別)`；bit 讀取 `hr[n].k` 的型別視為 `u16`，所以同一陳述句的 `hr[0].1`、`hr[0].2`、`hr[0]` 只讀一次，而 `hr[0]:i16` 會另外讀。
- `if / else if` 鏈的所有條件屬於同一次求值，共用快取。
- bit 寫入的 read-modify-write 一律重新讀取，不使用快取。
- `while` 的條件每次迭代都是新的求值。

**D-016 wait 的細節（M3）**
- 至少求值一次；逾時前最後一次的等待會縮短為剩餘時間，然後再求值一次才判定逾時。
- `LineWaiting.LastValue`：條件是比較運算時為**左運算元**的值（`wait hr[100].3 == 1` 顯示 `0`/`1`），否則為整個條件的值。
- 兩次輪詢之間、以及 `delay`，等待時間**至少**是要求的時間（以 `Stopwatch` 量測），可以晚、不會早；不足時以無條件進位的毫秒補等。原因：`Task.Delay(TimeSpan)` 會把毫秒無條件捨去，逾時前剩餘時間不到 1ms 時變成 `Task.Delay(0)` 立刻完成，`wait` 就在最後不到 1ms 內連續輪詢（FakeTransport 上量到 140 次；真實裝置上就是多送的封包）；另外它依系統 tick 計時，計時器解析度 1ms 時可能比要求早約 0.1–1ms 完成（量到 every 10ms 時間隔 9.98ms）。`InterpreterTests.Wait_UsesOptionWaitEvery` 在整個方案並行測試時偶發得到 39、117 次就是前者：每次最後一段剩餘時間落在 1ms 內的機率取決於時序。最後一次等待因進位與計時器粒度，逾時判定最多晚約一個系統 tick。

**D-017 迴圈最小間隔（M3）**
規格 6.5 要求迭代之間至少 1ms。Windows 上 `Task.Delay(1)` 實際約 15ms，所以改為「量測本次迭代耗時，不足 1ms 時以 `Task.Yield()` 補足」。可由 `InterpreterOptions.MinLoopIteration` 調整。

**D-018 connect（M3、M4）**
- 新的 `connect` 會關閉前一個連線（MVP 不支援多連線）。
- 連線本身的時間上限即 `timeout` 選項（RTU 多給 1 秒開埠時間）。
- `unit` 陳述句只改變之後請求的 slave id，不重新連線。

## 執行控制與事件

**D-019 事件順序與 LineResult（M3）**
- 每個陳述句：（若要停下）`Paused` → `LineEntered` → …（封包、log、`LineWaiting`）… → `LineExited`。
- 複合陳述句的 `LineEntered` / `LineExited` 包住整個區塊的執行；迴圈本身不在每次迭代重複 `LineEntered`，迴圈內陳述句的 `LoopIterations` 由外到內列出目前的迭代次數（0-based）。
- `LineResult` 增加 `Stopped`（規格只列 Ok / Failed）：被 Stop 中斷的行不應標成失敗。
- `while` 條件、`else if` 條件產生的封包，`Span` 是該 `while` / `else if` 的位置。

**D-020 事件佇列（M3）**
自訂 `ExecEventQueue`（`System.Threading.Channels` 的 DropOldest 會丟任何事件，不符規格）。滿了時丟最舊的 `FrameSent`/`FrameReceived`/`LineWaiting`；若佇列中沒有可丟的舊事件且新事件可丟，就丟新事件；不可丟的事件一律保留（暫時超過容量）。`DroppedCount` 記錄丟棄數。

**D-021 finally 期間不停下（M3）**
`finally` 執行時忽略斷點、Step、Pause，否則 Stop 之後可能卡在斷點直到 5 秒超時。`finally` 的陳述句仍會送出 `LineEntered` 等事件。
`FinallyResult` 額外帶 `Elapsed`。transport 在 `finally` 結束後才關閉。

**D-022 Stop 不中斷進行中的 Modbus 交易（M3、M4）**
NModbus 的 API 是同步的（async 版本只是包裝，不接受 CancellationToken）。中途放棄交易會讓下一個請求讀到舊回應，而 `finally` 還要用同一條連線。
做法：Stop 立即取消 `delay`、`wait` 的等待與迴圈；進行中的交易跑完或到 timeout（預設 1 秒）為止。「`delay 1h` 中 100ms 內停止」的完成條件不受影響。

**D-023 第二次 Stop（M5）**
Runtime 不提供「中止 finally」。CLI 的第二次 Ctrl+C 直接 `Environment.Exit(2)`。

## 傳輸

**D-024 NModbus 的封包擷取（M4）**
用 `CapturingStreamResource` 包住底層串流交給 NModbus（`CreateIpMaster(IStreamResource)` / `CreateRtuMaster(IStreamResource)`）：每次 `Write` 為一筆 TX；一次交易內所有 `Read` 合併為一筆 RX。
- `Retries = 0`（規格：MVP 不重試）。
- NModbus 的 `SlaveException.FunctionCode` 是回應中的值（已 `| 0x80`），轉換時還原為原始功能碼（M4 測試抓到的問題）。
- TCP 讀取逾時（`IOException` + `SocketError.TimedOut`）轉成 `TimeoutException`。

**D-025 FakeTransport 產生 Modbus TCP 格式的封包（M3）**
讓 trace、事件與 golden test 有真實的 bytes。不論 `connect tcp` 或 `rtu`，FakeTransport 都輸出 TCP 格式。

**D-026 RTU 測試（M4）**
使用一對記憶體序列埠（`InMemorySerial`）連接 NModbus RTU master 與 NModbus RTU slave，驗證 CRC 與封包內容。真實序列埠使用 `System.IO.Ports`（`SerialPortStreamResource`），沒有用 NModbus.Serial。

## CLI

**D-027 CLI 的輸出與結束代碼（M5）**
- 結束代碼增加 `4`：參數錯誤、檔案無法讀取（規格只定義 0–3）。
- stdout：log 與 trace；stderr：診斷、結束摘要（完成 / 失敗 / 已停止、finally 結果）。診斷附原始碼行與 `^` 標記。
- trace 除了規格的行與 TX/RX，另外輸出 `WAIT #n 值` 與 `LOG 訊息`；行文字會去掉行尾註解；封包屬於另一行時（`while` 條件重新求值、`else if`）會補印該行。
- 沒有 `--trace` 時只輸出 log 訊息本身。

**D-028 examples golden test（M5）**
`examples/expected/<name>.trace` 存在的範例會以 FakeTransport 執行 `run --trace`，時間戳與毫秒數正規化後比對。設定 `MODSCRIPT_UPDATE_GOLDEN=1` 可重新產生。
`spec_example.mbs` 由 M4 的整合測試對真實 NModbus slave 執行；`wait_start_bit.mbs` 需要真實裝置，只做靜態檢查。所有範例都必須通過 `check`。

## GUI（M6）

**D-029 框架與 MVVM 分工**
WPF（.NET 8）+ AvalonEdit 編輯器。MVVM 同時使用 CommunityToolkit.Mvvm 與 ReactiveUI，分工如下：
- CommunityToolkit：可繫結屬性（`[ObservableProperty]`）、檔案與面板的簡單命令（`[RelayCommand]`）。
- ReactiveUI / System.Reactive：Run / Step / Pause / Stop 用 `ReactiveCommand`，可否執行由 `WhenAnyValue(RunState)` 推導；事件批次、即時檢查的節流、經過時間計時都用 Rx。
- `WhenAnyValue` 直接用在 CommunityToolkit 的 `ObservableObject` 上（ReactiveUI 支援任何 `INotifyPropertyChanged`），不需要 `ReactiveObject`。

**D-030 分層：service 層獨立成 `ModScript.Ui.Core`**
- `ModScript.Ui.Core`（net8.0，不依賴 WPF）：
  - service：`IScriptRunService`（編譯、建立 Interpreter / ExecutionControl、事件批次、RunState）、`IScriptCheckService`（背景靜態檢查）、`IScriptFileService`（UTF-8 讀寫）、`ITransportProvider`（真實裝置 / 模擬裝置）。
  - 彙整模型：`LineStateTracker`（每行狀態、迴圈圈數）、`PacketLog`（封包分組 + ring buffer）、`OutputLog`（log ring buffer）。
- `ModScript.Ui`（WPF）：ViewModel 只做協調；View、AvalonEdit 擴充（margin、renderer）；`App` 為 DI 組裝點（Microsoft.Extensions.DependencyInjection）。
- 對話框透過 `IDialogService`，ViewModel 不直接碰視窗。

**D-031 30 Hz 節流**
`ScriptRunService` 把 Interpreter 事件以 `Buffer(33ms)` 打包成批次，ViewModel 每批套用一次並觸發一次重繪；`ScriptEditor` 在同一個 dispatcher 週期內只重繪一次（Render 優先權）。每次執行的最後一批一定含 `ScriptFinished`，送出後 RunState 才回到 Idle。
`Paused` 事件由 service 的事件迴圈即時改變 RunState（不等批次），讓 Run / Step 按鈕立即可用；行的藍色標示則隨批次更新（最多 33ms 延遲）。

**D-032 封包面板的分組規則**
- 每次 `LineEntered` 之後的第一個封包開新群組；封包行號和上一組不同時也開新群組（`while` 條件、`else if` 重新求值）。
- TX 與之後的 RX 配成一筆交易；RX 為 exception response（功能碼最高位元為 1）時整組標紅。
- 收到 `LineWaiting` 的群組視為 wait 群組：預設收合，標題顯示「×N，最後值 X」；只保留最後 20 筆交易（輪詢次數仍完整累計），避免長時間 wait 佔滿 ring buffer。
- ring buffer 以交易數計，預設 10,000；超過時從最舊的群組丟起。log 面板同樣是 10,000 筆。
- 雙擊群組標題跳到該行。

**D-033 行狀態與迴圈圈數**
顏色：執行中（黃）、等待（橘，行尾顯示輪詢次數與最後值）、完成（綠）、失敗（紅）、停止（灰）；暫停行為藍底加左側色條，margin 顯示箭頭。
迴圈圈數：執行開始時由 AST 算出每個陳述句外層的迴圈行，`LineEntered.LoopIterations` 由外到內對應，於迴圈行尾顯示「第 N 圈」。停在迴圈內第一行之前（`Paused` 先於 `LineEntered`）時，圈數會在該行真正開始後才更新。
執行**結束時**只留下需要注意的行：失敗（紅）與停止（灰）；完成的綠色、迴圈圈數、wait 資訊都清掉（使用者要求：成功跑完不要殘留綠色）。留下的紅 / 灰保留到下次執行、開新檔、開檔，或**編輯文字**為止。行狀態以行號記錄，一旦增刪行就會對到錯的行，所以只要在閒置時改動文字就整個清除（不嘗試跟著文字移動）。執行中編輯器唯讀，不受影響。

**D-034 EditorViewModel 持有 AvalonEdit 的 TextDocument**
TextDocument 不是視覺元件，放在 ViewModel 可以用 `TextAnchor` 讓斷點跟著插入 / 刪除的文字移動，並在背景以不可變的 snapshot 做即時檢查。斷點行改變時同步給 `IScriptRunService`（執行中也會立即套用到 ExecutionControl）。
執行中編輯器為唯讀，避免行號與執行中的 AST 對不上。

**D-035 即時靜態檢查**
文字變更後 400ms 沒有再改才檢查（`Throttle`），新的檢查會取消舊的（`Switch`）；結果顯示為波浪底線與「問題」分頁。執行前仍會完整檢查一次，有錯誤就不執行並切到「問題」分頁。

**D-036 模擬裝置**
工具列「模擬裝置」改用記憶體內的 `FakeTransport`（2ms 延遲）取代真實連線，讓沒有 PLC 時也能試跑。這不是 Modbus slave 模式（SPEC 範圍外），只是測試用的假 transport；每次執行都是全新、全為 0 的裝置。

**D-037 關閉視窗與狀態來源**
關閉視窗時若在執行中，詢問後呼叫 `StopAndWaitAsync`（等 finally 完成）再關閉；再檢查未儲存的變更。判斷是否執行中以 service 的 `State` 為準（ViewModel 的 `RunState` 經過 dispatcher，可能慢一拍）。

**D-038 snapshot 模式（版面檢查）**
`ModScript.Ui.exe --snapshot out.png [--open x.mbs] [--sim] [--run|--step] [--break N] [--after ms] [--size WxH]` 會在畫面外開視窗、執行指定動作後把視窗畫成 PNG 再結束。`docs/images/` 的截圖由此產生。

## 平台

**D-039 .NET 10、slnx 與 WPF 的 TFM**
- 所有專案改為 `net10.0`（GUI 與 GUI 測試為 `net10.0-windows10.0.19041.0`），`global.json` 鎖 SDK 10.0.401（`latestFeature`）。SPEC 第 2 節原寫 .NET 8，依使用者指示升級。
- 方案檔改用 `ModScript.slnx`（需 SDK 9.0.200 以上 / Visual Studio 2022 17.13 以上）。
- WPF 專案的 TFM 必須帶 Windows 版本：ReactiveUI.WPF 20 只提供 `-windows10.0.19041` 的組件，用 `net*-windows` 時 NuGet 會退回 .NET Framework 版本（NU1701 警告）。

**D-040 深色模式**
- 色彩分成 `Themes/Colors.Light.xaml` 與 `Themes/Colors.Dark.xaml`（key 必須相同，有測試檢查），放在 `Application.Resources.MergedDictionaries[0]`；樣式（`Theme.xaml`）與畫面一律以 `DynamicResource` 參照，切換時即時更新。
- WPF 預設的 CheckBox、ScrollBar、ScrollViewer 角落、ToolTip、TabControl 會畫出系統淺色，所以補上自訂樣式；沒有改用 .NET 9+ 的 Fluent `ThemeMode`（仍屬實驗性 API，且會改變既有控制項的尺寸與外觀）。
- 編輯器（AvalonEdit）不吃 WPF 資源：`EditorPalette` 有淺色 / 深色兩組（背景、行號、選取、行狀態、徽章、波浪線），xshd 的顏色寫成 `$Name$` 佔位，載入時代入該主題的顏色。`ScriptEditor.IsDark` 繫結到 `MainViewModel.IsDarkTheme`。
- 主題偏好（跟隨系統 / 淺色 / 深色）由 Core 的 `IAppSettingsService` 存到 `%AppData%\ModScript\settings.json`；檔案損毀或無法寫入時使用預設值，不影響程式。
- 「跟隨系統」讀取 `HKCU\...\Themes\Personalize\AppsUseLightTheme`，並監聽 `SystemEvents.UserPreferenceChanged`，Windows 切換主題時即時跟著換。
- 標題列以 `DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE)` 切換深色。
- snapshot 模式加上 `--theme light|dark|system`，且使用暫存的設定檔，不會改到使用者的偏好。

## 給 AI Agent

**D-041 CLI 的 agent 友善選項**
- `check --json`：診斷以 JSON 輸出到 stdout（`file`、`ok`、`errors`、`warnings`、`diagnostics[]`，行欄 1-based），stderr 不輸出，中文不跳脫。
- `run --sim`：用 FakeTransport 取代真實連線（不是 Modbus slave 模式），讓 agent 與使用者在沒有設備時驗證流程與封包；`--set 空間[位址]=值` 設定初始值（0-based 協定位址，暫存器 -32768–65535，bit 為 ON/OFF/1/0），必須搭配 `--sim`。
- 選項錯誤（`--set` 沒有 `--sim`、`--json` 用在 run、`--sim` 用在 check、多個檔案）一律結束代碼 4。

**D-042 專案內附的 skill 與 agent 文件**
- `skills/modscript/`：Agent Skills 格式（`SKILL.md` + `references/`），內容自成一體，是 ModScript 語言給 agent 的正式文件；README 與 AGENTS.md 都指向它。
- `.claude/skills/modscript/SKILL.md` 只是讓 Claude Code 在專案內自動發現的入口，內容指向 `skills/modscript/`；name / description 必須與主 skill 相同（有測試）。
- `AGENTS.md`（通用 agent 說明）、`CLAUDE.md`（`@AGENTS.md`）、`llms.txt`（索引）。
- `DocumentationTests`：文件中所有 ` ```mbs ` 範例都要通過靜態檢查且沒有警告；第一行寫 `// expect: MSxxxx` 的錯誤範例必須剛好產生那些錯誤代碼。`DiagnosticCodes`、`RuntimeCodes` 的每個代碼都必須出現在 diagnostics.md；文件中的相對連結必須存在。

## Formatter

**D-043 formatter（`modscript fmt`、GUI Ctrl+Shift+F）**
- 規格沒有 formatter，依使用者要求新增。實作在 `ModScript.Language/ScriptFormatter.cs`，CLI 與 GUI 共用。
- lexer 的 `COMMENT` 由 `skip` 改為 `channel(HIDDEN)`：parser 只讀預設通道，行為不變；formatter 讀全部 token 才能保留註解。
- 以 token 逐行處理（ModScript 一行一個陳述句），不改變任何 token 的內容；字串（含插值）原樣保留。規則見 `skills/modscript/references/cli.md`。
- 行尾註解盡量維持原本的欄位（尊重使用者對齊的註解），放不下時與程式碼間隔 2 格；這個規則是冪等的。
- 有語法錯誤時不格式化（CLI 結束代碼 3、檔案不動；GUI 切到「問題」分頁）。只有靜態檢查錯誤（例如 MS1109）仍可格式化。
- `FormatResult.LineMap` 記錄原始行 → 新行；GUI 用它把斷點與游標移到對應的行，整份文字以一次取代完成（一次 Ctrl+Z 復原）。執行中不能格式化（編輯器唯讀）。
- `fmt` 的結束代碼：`--check` 有檔案需要格式化時為 1（與 prettier / black 的慣例一致），語法錯誤 3，參數或檔案錯誤 4。
- 測試：格式化前後 AST 相同（忽略位置）、冪等、註解完整保留；examples 與文件中的 ` ```mbs ` 範例必須已是格式化後的樣子。
