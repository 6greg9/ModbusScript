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
| M6 GUI | 完成（Avalonia UI，見 D-048） | `tests/ModScript.Ui.Tests`（service、模型、ViewModel） |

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
- 例外：行首的 ID 後面接 `+=`、`-=`、`*=`、`/=`、`%=`（運算子和 `=` 相連）時，是其他語言的寫法，訊息改成提示改寫：「沒有「i += …」的寫法；請寫成 i = i + …」。代碼仍是 MS1001。（`i = …` 是合法的指定陳述句，見 D-058。）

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
- `let x = ...` 時若外層已有 `x`，則重新指定外層的 `x`（規格：「宣告或重新指定變數」）。`x = ...`（D-058）只能指定已宣告的變數。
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
執行**結束時**只留下需要注意的行：失敗（紅）與停止（灰）；完成的綠色、迴圈圈數、wait 資訊都清掉（使用者要求：成功跑完不要殘留綠色）。因為 `finally` 成功的行也會被清掉，主程式失敗時畫面只剩紅行，使用者會以為 finally 沒有執行（使用者回報）；所以輸出面板在 finally 成功時也固定加一筆「finally 完成（N ms）」（失敗、逾時本來就會加）。編輯器的行狀態不做例外。留下的紅 / 灰保留到下次執行、開新檔、開檔，或**編輯文字**為止。行狀態以行號記錄，一旦增刪行就會對到錯的行，所以只要在閒置時改動文字就整個清除（不嘗試跟著文字移動）。執行中編輯器唯讀，不受影響。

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
- 所有專案改為 `net10.0`（GUI 與 GUI 測試為 `net10.0-windows10.0.19041.0`），`global.json` 鎖 SDK 10.0.401（`latestFeature`；D-059 起不再鎖 SDK）。SPEC 第 2 節原寫 .NET 8，依使用者指示升級。
- 方案檔改用 `ModScript.slnx`（需 SDK 9.0.200 以上 / Visual Studio 2022 17.13 以上）。
- WPF 專案的 TFM 必須帶 Windows 版本：ReactiveUI.WPF 20 只提供 `-windows10.0.19041` 的組件，用 `net*-windows` 時 NuGet 會退回 .NET Framework 版本（NU1701 警告）。

**D-040 深色模式**
- 色彩分成 `Themes/Colors.Light.xaml` 與 `Themes/Colors.Dark.xaml`（key 必須相同，有測試檢查），放在 `Application.Resources.MergedDictionaries[0]`；樣式（`Theme.xaml`）與畫面一律以 `DynamicResource` 參照，切換時即時更新。
- WPF 預設的 CheckBox、ScrollBar、ScrollViewer 角落、ToolTip、TabControl 會畫出系統淺色，所以補上自訂樣式；沒有改用 .NET 9+ 的 Fluent `ThemeMode`（仍屬實驗性 API，且會改變既有控制項的尺寸與外觀）。
- 編輯器（AvalonEdit）不吃 WPF 資源：`EditorPalette` 有淺色 / 深色兩組（背景、行號、選取、行狀態、徽章、波浪線），xshd 的顏色寫成 `$Name$` 佔位，載入時代入該主題的顏色。`ScriptEditor.IsDark` 繫結到 `MainViewModel.IsDarkTheme`。
- 主題偏好（跟隨系統 / 淺色 / 深色）由 Core 的 `IAppSettingsService` 存到 `settings.json`（D-046 起放在執行檔目錄，原本是 `%AppData%\ModScript\`）；檔案損毀或無法寫入時使用預設值，不影響程式。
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
- 實際執行（使用者要求：有格式檢查也要確認可執行）：文件中的範例（`// expect:` 除外）與 `examples/*.mbs` 都用全新的模擬裝置（全部為 0）各跑一次，平行執行；超過 1 秒還沒結束就 Stop（finally 照常執行）。只有 **script 本身的錯誤**算失敗：未被攔截的 `script` / `internal` 類別錯誤（D-044），含 finally 內的。`expect` / `wait` 逾時與 Modbus 錯誤不算（模擬裝置的狀態本來就和範例設想的真實裝置不同）；被 `try` 攔截的也不算（刻意示範）。另有測試確認這個檢查抓得到型別錯誤與 finally 內的錯誤。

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

## 錯誤處理

**D-044 `try` / `catch` / `retry`**
SPEC 第 10 節把 `try { } catch { }` 列為之後的擴充；依使用者要求實作，目的是讓長時間執行的 script 在斷線、逾時後能自己恢復，不必整支結束。

語法：

```
stmt        : ... | tryStmt | retryStmt ;
tryStmt     : 'try' block catchClause+ ;
catchClause : 'catch' (errorKind (',' errorKind)*)? block ;
errorKind   : ID | 'fail' ;
retryStmt   : 'retry' ;
```

- `try`、`catch`、`retry` 成為保留字。既有 script 若用它們當變數名稱，會變成語法錯誤。
- 每個 `catch` 必須接在前一個區塊的 `}` 後面、同一行（和 `else` 相同）。
- 不指定類別的 `catch` 攔截所有類別，只能是最後一個。

錯誤類別：所有執行期錯誤（MS3xxx）都可以攔截，並依類別分流，不必記代碼。

| 類別 | 代碼 | 什麼時候發生 |
|---|---|---|
| `fail` | MS3001 | 執行到 `fail`（script 自己判定失敗） |
| `check` | MS3002、MS3003、MS3004 | `expect` 不成立、`wait` 逾時、`while` 逾時：裝置狀態不符預期 |
| `modbus` | MS3101 | 裝置回 exception response：通訊正常，但裝置拒絕這個請求 |
| `comm` | MS3102、MS3103、MS3104 | 通訊問題：裝置沒回應、斷線、連不上、尚未連線 |
| `script` | MS3201–MS3206 | script 本身的錯誤：型別、值範圍、除以 0、位址、寫入唯讀、未宣告變數 |
| `internal` | MS3999 | interpreter 內部錯誤 |

- 處理斷線用 `catch comm`。不指定類別的 `catch` 也會攔下 `script` 類別；配上 `retry` 時，寫錯的 script 會一直重試同一個錯誤，所以建議都指定類別。
- MS3301（finally 超時）在結構上無法攔截：它發生時 finally 的取消權杖已經觸發，`catch` 沒有時間可以執行。
- Stop 不是錯誤，永遠不會進 `catch`；`retry` 也不會讓 Stop 失效。
- 類別名稱不是保留字，只在 `catch` 後面有意義。新增執行期代碼時，要同時決定它的類別，並更新這張表與 diagnostics.md。

語意：

- `try` 區塊內發生錯誤時，`try` 剩下的陳述句不再執行，由第一個類別相符的 `catch` 處理；處理完從 `try` 陳述句的下一個陳述句繼續。
- 沒有相符的 `catch` 時，錯誤往外傳：由外層的 `try` 處理；都沒有時 script 失敗，進入 `finally`。
- `catch` 區塊內發生的錯誤也往外傳，不會被同一個 `try` 的其他 `catch` 攔截。
- `retry` 只能用在 `catch` 區塊內（含其中巢狀的 `if`、`repeat`），立即結束 `catch`，回到所屬 `try` 區塊的開頭重新執行。
  - `try` 區塊每次都是新的區塊範圍（D-008）；外層的變數會保留，可以用來計算失敗次數。
  - `retry` 次數沒有上限；要放棄就在 `catch` 內 `fail`（會往外傳）。
  - 巢狀 `try` 時，`retry` 回到它所在的 `catch` 所屬的那個 `try`。
- `break` 可以穿過 `try` / `catch`，跳出外層的迴圈。`retry` 不是迴圈，`catch` 內的 `break` 跳出的是外層的迴圈；沒有外層迴圈時是 MS1107。
- `try` 可以巢狀，也可以用在 `finally` 內（仍受 5 秒上限）；`finally` 內不可使用 `retry`（MS1111，理由與 `loop` 相同）。
- `finally` 不變：整支 script 最後執行一次。

錯誤資訊：`catch` 區塊內（含巢狀區塊）有四個唯讀變數。

| 變數 | 型別 | 內容 |
|---|---|---|
| `error_kind` | String | 錯誤類別，如 `"comm"` |
| `error_code` | String | 診斷代碼，如 `"MS3103"` |
| `error_message` | String | 診斷訊息，與 CLI 顯示的相同 |
| `error_line` | Int | 發生錯誤的行號 |

- String 新增 `==`、`!=`（只限兩邊都是 String），讓 `if error_code == "MS3103"` 這類判斷可以寫；String 的其他運算仍是 MS3201（D-010）。
- 在 `catch` 外使用它們 → MS1101（未宣告）。在 `catch` 內用 `let` 指定它們 → MS1114。

連線狀態：

- MS3103（連線錯誤）發生後，interpreter 立即關閉該連線。重新 `connect` 之前的讀寫一律是 MS3104，不會再對壞掉的連線等 timeout。理由：這時 socket / 序列埠已經不能用，留著只會產生難懂的錯誤。
- 不自動重連。重連的位置與時機要寫在 script 裡，trace 與 GUI 才看得到「何時斷、何時重連」；自動重連會把斷線藏起來。
- MS3102（逾時）保留連線：逾時不代表連線壞了，RTU 接多個 unit 時，一台沒回應不該連帶斷掉其他台。但下一筆交易前先清空接收緩衝區，避免把遲到的回應當成下一筆的回應。
- MS3101（例外回應）表示連線正常，不做處理。
- 拔線通常是 MS3102（逾時），不是 MS3103。`comm` 類別同時涵蓋 MS3102–MS3104，所以拔線、斷線、連不上都由同一個 `catch comm` 處理；把 `connect` 放在 `try` 開頭，每次 `retry` 都會重連。
- 不提供「是否已連線」的查詢，也不新增 `throw`：
  - socket 的連線狀態只反映最後一次 I/O 的結果。對方重開機、拔線後，在下一次收發之前它仍然顯示已連線，不能拿來判斷。唯一可靠的檢查是真的送一筆交易，而任何讀寫在壞掉的連線上本來就會丟出 `comm` 類別的錯誤。
  - `try` 內的 `fail` 可以被攔截（`fail` 類別），所以 `if … { fail "…" }` 就能自己判定失敗並丟出。`expect … else fail "…"` 失敗時仍是 MS3002（`check` 類別），`else fail` 只是把訊息換成自己寫的。
  - 長時間只有 `delay`、沒有讀寫時，斷線要到下一次讀寫才會發現；需要及早發現時，把長 `delay` 拆短，中間插一個讀取當心跳。

不採用 goto / 標籤：

- `#` 已經是註解（與 `//` 相同），`#標籤` 會改變現有 `# 註解` 的意義，是破壞性變更。另外 ID 只允許英文字母、數字、底線，中文標籤還要改詞法。
- goto 可以跳進或跳出區塊：跳進 `loop` / `if` / `try` 的中間會遇到未宣告的變數和不存在的迴圈狀態；跳出 `finally` 會破壞「Stop 一定停得下來、finally 一定收尾」的保證。把這些都禁止之後，只剩「跳回所在或外層區塊的某一行」，而這正是 `retry`（回到 `try` 開頭）或外層 `loop` 已經能表達的事。
- 靜態檢查（MS2002 沒有阻塞的迴圈、MS1101 依原始碼順序判定變數）與 GUI 的迴圈圈數（D-033）都以區塊結構為前提；加入 goto 後，它們都要改成控制流程圖分析。

靜態檢查：

| 代碼 | 嚴重度 | 規則 |
|---|---|---|
| MS1111 | Error | （擴充）`finally` 內使用 `retry` |
| MS1114 | Error | 在 `catch` 內指定 `error_kind`、`error_code`、`error_message`、`error_line` |
| MS1115 | Error | `catch` 的類別錯誤：未知的類別、同一個 `try` 中重複的類別、不指定類別的 `catch` 不是最後一個 |
| MS1116 | Error | `retry` 不在 `catch` 區塊內 |
| MS2004 | Warning | 會重試的 `catch`（含 `retry`，或 `try` 位於迴圈內）裡沒有任何 `delay` 或 `wait`：錯誤若立即發生（例如連線被拒），會變成高速重試 |

事件與顯示：

- 發生錯誤的那一行照常送出 `LineExited(Failed)`。另外新增兩個不可丟棄的事件（D-020）：`ErrorCaught(時間, catch 的位置, 類別, Diagnostic)`、`TryRetried(時間, try 的位置, 第幾次)`。
- CLI：stderr 印出 `檔名(行,欄): warning MS3103: …（已被第 N 行的 catch 攔截，類別 comm）`，附原始碼行與 `^`；`--trace` 在 catch 行下加上 `CATCH comm MS3103 訊息`，在 try 行下加上 `RETRY #n`。被攔截的錯誤不影響結束代碼。
- GUI：行狀態沿用 D-033（失敗的行為紅色，下一次成功執行該行就恢復）；`try` 行行尾顯示「重試 N 次」，和迴圈圈數一樣在執行結束時清除；輸出面板加一筆 Warning「已攔截（第 N 行的 catch，類別 comm）：MS3103 …」；編輯器把 `try`、`catch`、`retry` 標成關鍵字。
- MS3103 的連線關閉在 interpreter 統一處理（任何陳述句以 MS3103 失敗時），所以「回應長度不足」與 TCP 位址無效也會關閉連線。
- 逾時後清空緩衝區實作在 `NModbusTransport`：逾時（`TimeoutException`，或 TCP 的 `SocketError.TimedOut`）後，下一筆交易前呼叫 `DiscardInBuffer`。測試 `NModbus_AfterTimeout_DiscardsLateResponse` 確認沒有清空時，遲到的回應會造成 transaction id 不符（MS3103）。
- 測試：`tests/ModScript.Language.Tests/TryCatchTests.cs`（語法、靜態檢查、格式化）、`tests/ModScript.Runtime.Tests/TryCatchTests.cs`（執行期、CLI、NModbus）、`tests/ModScript.Ui.Tests/TryCatchModelTests.cs`。

建議的長時間執行寫法：

```
let failures = 0
try {
    connect tcp "192.168.1.10:502" timeout 2s
    let failures = 0  // 連上了就把外層的計數歸零（D-008）
    loop {
        wait di[0] == ON
        expect ir[0] < 800
        coil[0] = ON
        wait di[0] == OFF
        coil[0] = OFF
    }
} catch comm {
    let failures = failures + 1
    log "通訊失敗第 {failures} 次（第 {error_line} 行 {error_code}）：{error_message}"
    if failures >= 10 {
        fail "連續 10 次通訊失敗，放棄"
    }
    delay 5s
    retry
} catch check {
    log "裝置狀態不符：{error_message}，重新開始"
    delay 1s
    retry
}
finally {
    coil[0] = OFF
}
```

- 斷線、拔線、連不上 → `catch comm`：記錄、等 5 秒、`retry` 回到 `try` 開頭重連。連續 10 次失敗時 `fail`，這個錯誤往外傳，script 失敗並執行 `finally`。
- `expect` 不成立 → `catch check`：等 1 秒後從頭再來。
- 其他類別（例如 `script`）沒有 `catch`，照舊讓 script 失敗。
- MS1108 依原始碼順序判定，`try` 內的 `connect` 也算，所以不需要在檔案開頭另外 `connect`。從未連上就執行 `finally` 時，其中的寫入是 MS3104，另外回報。

影響範圍：文法、AST、AstBuilder、Analyzer、Interpreter、Formatter（多個 `catch` 子句）、執行事件、CLI 輸出、GUI（行狀態、重試次數、輸出面板）、`skills/modscript/references/`（language、diagnostics）、SPEC 第 9、10 節的「不支援」清單。

## 編輯器自動完成

**D-045 GUI 自動完成**
SPEC 沒有自動完成；依使用者要求加在 GUI 編輯器。目的：打字時依游標位置列出可以接的關鍵字、變數、型別、錯誤類別等，並附上說明，不必翻文件。

使用者已決定：

- 打字時**自動跳出**，也可以用 Ctrl+Space 手動叫出。
- **只用 Tab 確認**。Enter 照舊換行（清單開著時按 Enter 會先關掉清單再換行），Esc 關閉。清單沒開時 Tab 照舊是縮排。
- **不做範本**（snippet）：確認後只插入那個字，不展開成整段。

判斷情境：打字打到一半時 script 通常是語法錯的，不能依賴完整 parse。做法是看游標前面的文字：

- 目前這一行：自己掃描游標前的字元（要能處理還沒關的字串、還沒關的 `{`），判斷游標在哪種位置。
- 前面的行：用 lexer 切 token（`COMMENT` 在 hidden channel，忽略），以大括號追蹤目前所在的區塊，以及是否在 `catch` 區塊、`finally` 區塊內。
- 註解內、字串的一般文字內、數字中間（`500▌`、`hr[0].3▌`）、`connect` 的位址字串內不跳出。

情境與候選：

| 游標位置 | 例子 | 候選 |
|---|---|---|
| 行首 | `wa▌` | 陳述句關鍵字：`connect unit option let wait delay expect fail log if repeat while loop break try retry`、可寫入的位址空間 `coil hr`（`di` `ir` 唯讀，不列）。`break` 只在迴圈內、`retry` 只在 `catch` 內（不在 `finally` 內）、`finally` 只在最外層且檔案中還沒有 `finally` 時列出；`finally` 內不列 `while` `loop`（MS1111） |
| `} ` 之後 | `} ▌` | 剛關掉的是 `if` / `else if` 區塊時列 `else`；是 `try` 或 `catch` 區塊時列 `catch` |
| `connect ` 之後 | `connect ▌` | `tcp`、`rtu` |
| connect 選項 | `connect rtu "COM3" ▌` | rtu：`baud parity stopbits unit timeout`；tcp：`unit timeout`。已寫過的選項不列。`parity` 後面列 `N E O` |
| `option ` 之後 | `option ▌` | `byteorder addressing write_mode wait_every` |
| option 的值 | `option byteorder = ▌` | byteorder：`ABCD CDAB BADC DCBA`（說明附位元組順序）；addressing：`zero_based one_based`；write_mode：`auto fc16` |
| 位址後的 `:` | `hr[104]:▌` | `u16 i16 u32 i32 f32 f64`（附暫存器數）；只在 `hr`、`ir` 後面 |
| `catch` 類別 | `} catch ▌`、`} catch comm, ▌` | `fail check modbus comm script internal`，附代碼範圍與說明；同一個 `try` 已用過的類別不列 |
| `wait` 條件之後 | `wait di[0] == ON ▌` | 還沒寫過的 `every`、`timeout`、`else` |
| `while` 條件之後 | `while hr[0] < 3 ▌` | `timeout` |
| `expect` 條件之後 | `expect hr[0] == 1 ▌` | `else` |
| `else ` 之後（wait / expect） | `… else ▌` | `fail` |
| `repeat n ` 之後 | `repeat 3 ▌` | `as` |
| 運算式 | `let a = ▌`、`if ▌`、`hr[0] = ▌`、字串插值 `"{▌` | 看得到的變數、`coil di hr ir`、`ON OFF true false`、`not`；運算元後面列 `and or`（方括號內、`every` / `timeout` 的時間與 `repeat` 次數後面不列） |
| `catch` 區塊內的運算式 | `log "{err▌` | 再加上 `error_kind error_code error_message error_line` |

變數：往回掃游標前面的 `let 名稱` 與 `repeat … as 名稱`，配合大括號判斷區塊範圍（D-008），已離開區塊的變數不列。同名只列一次。

跳出與篩選：

- 在有候選的位置打出名稱的第一個字元、打 `:`（位址後）、或在 `connect`、`option`、`catch`、`,`（catch 類別）、`=`（option）後面打空白時自動跳出。名稱字元只在單字開頭跳出：單字打到一半按過 Esc，繼續打不會再跳出（要的話按 Ctrl+Space）。
- 清單開著時打了非名稱字元（空白、運算子…）就關閉，不會插入候選。
- 一邊打字一邊篩選；比對不分大小寫，插入時用正確的大小寫（`on` → `ON`）。前綴相符的排在前面，其次是包含。沒有任何相符時清單自動關閉。
- 只剩一個候選而且已經完全打完時不跳出（例如打完 `loop`）。
- 執行中編輯器唯讀，不跳出。

說明欄：清單旁顯示選中項目的說明。內容寫在 Language 專案的補全模組裡（不在執行時讀 md 檔），文字與 `language.md`、`diagnostics.md` 一致；例如 `comm` 顯示「MS3102–MS3104：沒回應、斷線、連不上、尚未連線」，`CDAB` 顯示「word swap，低字在前（很多 PLC）」。

架構：

- `ModScript.Language/Completion/`：純邏輯，輸入「原始碼 + 游標位置」，輸出「要取代的文字範圍 + 候選（文字、種類、說明）」。不依賴 WPF 與 ANTLR 以外的套件，之後的 Language Server（SPEC 第 10 節）可以沿用。
- `ModScript.Ui`：`ScriptEditor` 監聽 `TextArea.TextEntering` / `TextEntered` / caret 移動，把候選放進 AvalonEdit 的 `CompletionWindow`（子類別 `ScriptCompletionWindow`，在 `Editor/CompletionSupport.cs`）。篩選與排序由 `ScriptCompletion` 負責，關掉 AvalonEdit 自己的篩選，兩邊的規則才會一致。種類用靠右的灰色文字標籤區分（關鍵字、變數、位址、型別、錯誤類別、選項、常數）。
- Enter：`ScriptCompletionWindow.OnKeyDown` 收到 Enter 時關掉清單、不標成 Handled，編輯器照常換行（含自動縮排）。
- 深色模式：不新增色彩 key。視窗背景與框線用 `PanelBack` / `PanelBorder`，項目用 `Theme.xaml` 的 `PlainItem`（選取色 `ListSelected`），都以 resource reference 設定（D-040）。沒有套用 `PlainList`：它設定的 `VirtualizationMode` 在清單量測後不能再改，主題資源較晚生效時會丟例外（測試抓到）。說明以 ToolTip 顯示，沿用主題的 ToolTip 樣式。

測試：

- Language：表格式測試，每一列是「含游標標記的原始碼 → 預期的候選」，涵蓋上表每種情境、區塊範圍、語法錯誤中的檔案、不該跳出的位置。
- 一致性：文法的每個關鍵字都必須出現在某個情境的候選中；每個錯誤類別、option key / 值都必須有說明。避免之後改了語言卻忘了補全。
- GUI（STA）：打字會開出清單、Tab 插入、Enter 換行並關閉清單、執行中不跳出、深色模式下清單的背景色來自主題。
- 檔案：`tests/ModScript.Language.Tests/CompletionTests.cs`、`tests/ModScript.Ui.Tests/CompletionUiTests.cs`。

不做：範本、行內灰字建議、依使用頻率排序、hover 說明、函式簽章提示。

## 執行紀錄

**D-046 log 寫入檔案；設定檔放在執行檔旁**
GUI 的輸出面板只存在記憶體（最多 10,000 筆，關閉就沒了），CLI 只印到 stdout；用 `try` / `retry` 長時間監看時無法事後查紀錄。依使用者要求，執行時把紀錄寫進檔案。

由 GUI / CLI 寫檔，**不新增語法**：路徑寫在 script 裡會跟著檔案搬到別台電腦，語言也不必處理檔案 I/O；同一支 script 不改就能決定要不要寫、寫到哪裡。

內容：每次執行一個檔，一行一筆，絕對時間 + 等級 + 行號（`RunLogFormatter`）。

```
2026-11-25 14:15:11.000  INFO   開始執行 showcase（模擬裝置）
2026-11-25 14:15:11.237  LOG    L27  陣列 [1, 2, 3, 4]，f32 3.14 …
2026-11-25 14:15:12.410  WARN   L76  已攔截（第 78 行的 catch，類別 check）：MS3002 急停未解除
2026-11-25 14:15:15.902  ERROR  L65  失敗（4.902 s）：MS3002 設定值沒有寫進去
2026-11-25 14:15:15.909  INFO   finally 完成（7 ms）
```

- 預設寫入：`log` 訊息、開始 / 結束（附總時間；超過 1 小時寫成 `h:mm:ss`）、被攔截的錯誤（D-044）、失敗原因、finally 結果，和 GUI 輸出面板相同。
- 「含封包」（GUI）/ `--log-trace`（CLI）：另外寫 `TRACE` 行：`TX` / `RX`、`WAIT #n`、`RETRY #n`。預設不寫（`wait` 輪詢一天會有幾十萬筆）。
- 事件佇列滿了只會丟封包與輪詢事件（D-020），`LogEmitted` 不會被丟；GUI 在讀事件的背景迴圈寫檔（原始事件，不經 30 Hz 批次），所以檔案是完整的，不受 GUI 的 10,000 筆上限影響。
- 訊息內的換行：續行縮排對齊訊息開頭。UTF-8（無 BOM），換行 CRLF。

位置（使用者決定：**不依賴 Windows 環境變數**）：

- log：**執行檔所在目錄下的 `logs\`**（`AppContext.BaseDirectory`）。檔名 `<script 名稱>_<yyyyMMdd-HHmmss>.log`，未存檔的新 script 用 `untitled`，檔名不合法的字元換成 `_`，同一秒已有檔案時加 `_2`、`_3`。
- 設定檔 `settings.json` 也改放在執行檔目錄（原本在 `%AppData%\ModScript\`，見 D-040）。舊位置的設定不搬移，第一次執行新版時偏好回到預設值。
- 執行檔放在沒有寫入權限的位置（例如 `C:\Program Files`）時：log 照「寫檔失敗」處理；設定檔照 D-040 的規則（寫不進去不影響程式，只是偏好不會被記住）。
- 用 `dotnet run` 開發時，執行檔目錄是 `bin\Debug\…`，log 與設定檔都在那裡（`bin\` 不提交）。

分檔與保留：

- 超過 **10 MB** 或跨過午夜就換新檔（NLog `ArchiveAboveSize`、`ArchiveEvery = Day`），新檔是同名加序號（例如 `x_20261125-141511_01.log`）。
- 保留 **30 天**：每次開始執行時刪除資料夾中最後修改超過 30 天的 log 檔（`RunLogWriter.DeleteExpired`）。NLog 的 `MaxArchiveDays` 只管同一個檔名分出來的檔，涵蓋不了「每次執行一個檔名」，所以自己清。**只刪符合 ModScript 檔名規則**（`名稱_yyyyMMdd-HHmmss[_n].log`）的檔，資料夾裡其他 `.log` 不動；有測試確認 NLog 分出來的檔名也符合這個規則。

實作（`src/ModScript.Runtime/Logging/`）：

- 使用 **NLog 6**（使用者指定）：分檔、檔案開著時的寫入與 flush 用現成的功能。NLog 的參考加在 `ModScript.Runtime`（沒有另開專案），GUI 與 CLI 共用同一套格式與設定。
- 每次執行一個獨立的 `LogFactory`，以程式碼設定（不用 `NLog.config`、不用全域 `LogManager`）：GUI、CLI、並行的測試互不影響，使用者不需要編輯設定檔。
- 每筆 flush（`AutoFlush`、`KeepFileOpen`），程式當掉或斷電時最後幾筆不會遺失。寫入用沒有參數的 `LogEventInfo`，訊息裡的 `{}` 不會被 NLog 當成 message template。
- 寫檔失敗：NLog 會吞掉寫檔例外（script 不受影響），所以 `RunLogWriter.Create` 先建立資料夾並試寫，寫不進去就丟 `IOException`（訊息含路徑），由 GUI / CLI 提醒。執行中途才發生的錯誤（例如磁碟滿）由 NLog 吞掉，不另外提醒。

GUI：

- 工具列「寫入 log」（預設勾選）、「含封包」（只在閒置且有寫 log 時可以改）、「log 資料夾」按鈕（在檔案總管開啟，資料夾不存在就先建立）。前兩個選擇記在 `settings.json`。
- 開始執行時輸出面板顯示「log 檔：路徑」；寫不進去時顯示一筆 Warning（原因、script 照常執行、建議把程式放到可以寫入的資料夾或取消勾選），每次執行只提醒一次。
- 輸出面板加「匯出」：把目前畫面上的內容存成檔案（時間、行號、訊息，CRLF）。
- snapshot 模式（D-038）不寫 log。

CLI（`modscript run`）：

- `--log`：寫到執行檔目錄下的 `logs\`；`--log=<檔案或資料夾>` 指定位置（以 `.log` 結尾視為檔案，會附加在後面、仍會分檔；否則視為資料夾）；`--log-trace` 含封包（隱含 `--log`）。不加就不寫（stdout 本來就能導到檔案）。
- 用 `--log=路徑` 而不是 `--log 路徑`：`run` 的 script 路徑也是位置參數，分開寫會分不出哪個是 log 路徑。
- stderr 顯示「（log 寫入 路徑）」。寫不進去時不執行，結束代碼 4（D-027）；`check` 用 `--log`、`--log=` 沒有路徑也是 4。

測試：

- `tests/ModScript.Runtime.Tests/RunLogTests.cs`：每種事件的格式、多行訊息、檔名與同秒不覆蓋、UTF-8 無 BOM 與 CRLF、`{}` 原樣寫出、指定檔案時附加、超過大小分檔且每一行都在、舊檔清理只刪過期的 ModScript 檔、寫不進去丟 `IOException`、CLI 的 `--log=` / `--log-trace` / 結束代碼 4。
- `tests/ModScript.Ui.Tests/RunLogUiTests.cs`：run service 寫檔與回報路徑、寫不進去照常執行、設定讀入與保存（讀入時不回寫）、輸出面板顯示 log 檔、匯出、開啟資料夾、關閉時不產生檔案、設定檔位置與舊設定檔的預設值。

不做：寫入 Windows 事件記錄、遠端 log 伺服器、JSON 格式（之後有需要再加 NLog 的 JSON layout）。

## 字串

**D-047 `:ascii` 型別：暫存器讀寫成 ASCII 字串**
目前暫存器只能讀成數值；裝置的型號、序號、配方名稱這類 ASCII 文字只能用 `hr[a..b] == [0x4142, …]` 比對原始值，`log` 也只能印出十進位數字。依使用者要求新增型別，把一段暫存器當成 ASCII 字串讀寫。

命名用 `:ascii` 而不是 `:str`（使用者決定）：

- 現有的 `u16`、`i16`、`f32` 描述的是**暫存器裡的編碼**，不是讀出來的值型別（`u16` 與 `i16` 讀出來都是 Int）。`ascii` 說的是「每個位元組是一個 ASCII 字元」，與現有命名一致；`str` 只說「讀出來是字串」，沒說位元組怎麼換成字。
- `:str` 容易讓人以為能讀中文（Big5 / UTF-8），實際上只處理 ASCII。之後真的要支援其他編碼，就新增 `:utf8`、`:big5` 這類型別，和 `u16` / `i16` 並列。

語法與語意：

```
let model = hr[100..104]:ascii      // 5 個暫存器，最多 10 個字元
let tag = ir[20]:ascii               // 單一暫存器：2 個字元
log "型號 {model}"
if model == "ABC12" {
    log "符合"
}
hr[200..204]:ascii = "OK"            // 不足的部分補 0x00
```

- 只能用在 `hr`、`ir`（`coil` / `di` 是 MS1103）；不能和 `.bit` 並用（MS1113）。
- 每個暫存器 2 個字元，範圍長度沒有倍數限制（不受 MS1106 影響）；讀寫上限與一般暫存器相同（讀 125、寫 123 個暫存器，MS1105）。
- 讀出來是 **String**（不是陣列）；字串仍然只能用在 `log`、`fail`、`connect`、插值與 `==` / `!=`（D-010、D-044），比對區分大小寫。
- 新增 `DataType.Ascii`。讀取快取的鍵已含型別（D-015），`hr[0..4]:ascii` 與 `hr[0..4]` 會各自讀一次。

位元組順序：新增 `option ascii_order = AB | BA`。

- `AB`（預設）：每個暫存器的高位元組是第一個字元（`"AB"` 存成 `0x4142`），這是 Modbus 的大端序、也是最常見的做法。
- `BA`：低位元組在前（`"AB"` 存成 `0x4241`），部分 PLC 這樣存。
- 和 `option byteorder`（32 / 64 位元數值的字組順序）分開：兩者管的是不同的東西，混用會讓人搞不清楚 `CDAB` 對字串是什麼意思。

讀取：

- 依 `ascii_order` 把位元組串起來，遇到第一個 `0x00` 就結束（後面的內容忽略），再去掉尾端的空白。很多裝置用 `0x00` 或空白補滿固定長度，這樣 `model == "ABC12"` 不必管補位。
- 前面的空白保留；中間的空白保留。
- 不可列印的位元組（`0x01`–`0x1F`、`0x7F`–`0xFF`）顯示成 `\xNN`（例如 `\x9A`），不靜默換成 `?`：使用者才看得出是編碼不對（例如其實是 Big5 中文）。

寫入：

- 值必須是 String，否則 MS3201。
- 只接受可列印的 ASCII（`0x20`–`0x7E`），其他字元（中文、`\n`）是 MS3202，不轉換、不略過。
- 比範圍長是 MS3202（**不截斷**，和寫入數值超出範圍的規則一致）；比範圍短時，後面補 `0x00`；奇數長度時最後一個位元組補 `0x00`。
- 功能碼照 `write_mode`：單一暫存器在 `auto` 時用 FC06，其他用 FC16。

靜態檢查：

- `:ascii` 用在 `coil` / `di` → MS1103；和 `.bit` 並用 → MS1113（擴充既有代碼的說明，不新增代碼）。
- 型別推論：`hr[a..b]:ascii` 是 String，所以 `let s = hr[0..4]:ascii` 之後 `s + 1` 這類運算在執行期是 MS3201（D-010 的 String 限制本來就沒有靜態檢查）。
- `option ascii_order` 的值不是 `AB` / `BA` → MS1110。

連帶修改：

- 自動完成（D-045）：型別候選加上 `ascii`，option 候選加上 `ascii_order` 與 `AB` / `BA`；一致性測試會要求文法裡的新關鍵字都有說明。
- 語法高亮：`ascii` 加進型別的顏色。
- 文件：language.md（型別、option、字串）、diagnostics.md（MS1103 / MS1113 / MS3202 的說明）、cookbook 加一段「讀取型號字串並比對」。

測試：

- 讀取：`AB` / `BA`、遇到 `0x00` 結束、去掉尾端空白、單一暫存器、不可列印位元組變成 `\xNN`、插值與 `==`。
- 寫入：補 `0x00`、奇數長度、太長 MS3202、非 ASCII MS3202、非字串 MS3201、FC06 / FC16 的選擇。
- 靜態檢查：`coil[0..3]:ascii`、`hr[0].1:ascii`、`option ascii_order = CD`。
- 讀快取：同一陳述句中 `hr[0..1]` 與 `hr[0..1]:ascii` 各讀一次。

使用者已確認：預設 `AB`、讀取時「遇 `0x00` 結束 + 去尾端空白」、寫入太長時報錯不截斷、不可列印位元組顯示成 `\xNN`。

實作備註：

- `ascii` 成為保留字（文法的 `dtype` 多一個選項），`let ascii = 1` 是語法錯誤。
- 編碼在 `RegisterCodec.DecodeAscii` / `EncodeAscii`；`ReadKey` 的型別不同，所以同一陳述句中 `hr[0..1]` 與 `hr[0..1]:ascii` 各讀一次，兩次 `:ascii` 共用一次。
- 測試：`tests/ModScript.Runtime.Tests/AsciiTests.cs`（編解碼、讀寫、順序、功能碼、錯誤、快取）、`tests/ModScript.Language.Tests/AsciiLanguageTests.cs`（語法、靜態檢查、格式化）；自動完成的型別與 option 候選測試同步更新。

不做：其他編碼（Big5、UTF-8）、字串串接 / 長度 / 子字串、`:ascii` 的陣列（多個字串）。

**D-048 桌面介面移植到 Avalonia UI**

- GUI 與 GUI 測試採用跨平台 `net10.0`。Avalonia Fluent 主題與平台服務提供系統主題、檔案選擇和視窗生命週期，程式碼編輯器使用 AvaloniaEdit。
- 檔案選擇、儲存確認等對話框改用非同步呼叫。維持原有腳本、模擬、除錯、封包、log、設定檔格式與快照命令。
- GUI 測試透過 Avalonia Headless 執行，影像測試使用 Skia 驗證編輯器的繪圖。

## 多連線

**D-049 一支 script 同時連多台裝置：`connect … as 名稱`**
SPEC 第 10 節把多連線列為之後的擴充（`connect plc1 tcp …`、`plc1.hr[0]`）。目前新的 `connect` 會關閉前一個連線（D-018），同一支 script 不能同時操作「TCP 的 PLC + RTU 的電表」，也不能從一台讀值寫到另一台。
同一條匯流排或 gateway 後面的多台裝置，用 `unit` 就能處理，不需要這個功能。

語法改用 `as` 放在最後，不採用 SPEC 草稿的 `connect plc1 tcp …`：既有的 `connect` 一個字都不用改，`as` 本來就是關鍵字（`repeat … as i`）。

```
connect tcp "192.168.1.10:502" as plc
connect rtu "COM3" baud 19200 unit 3 as meter
connect rtu "COM3" baud 19200 unit 5 as inverter   // 和 meter 共用 COM3

plc.coil[0] = ON
wait meter.ir[0]:f32 > 220.0 timeout 5s else fail "電壓沒上來"
inverter.hr[10] = plc.hr[0]
expect inverter.hr[11].3 == ON
```

文法：

```
connectStmt : 'connect' transport=('tcp' | 'rtu') STRING connOpt* ('as' device=ID)? ;
regRef      : (device=ID '.')? space=('coil' | 'di' | 'hr' | 'ir')
              '[' expr ('..' expr)? ']' ('.' INT)? (':' dtype)? ;
```

裝置：

- **一個名稱代表「連線 + unit」**。`connect … unit 3 as meter` 之後，`meter.hr[0]` 一定送到 unit 3，不必往前找哪一行切過 `unit`。有名稱的裝置不接受 `unit` 陳述句；同一個埠上要用另一個 unit，就再宣告一個名稱。
- 不寫 `as` 的是**預設裝置**，不加前綴的位址（`hr[0]`）與 `unit` 陳述句都作用在它身上，行為和現在完全相同。既有 script 不受影響。
- 名稱必須是識別字（不能用運算式算出來），整個檔案共用，不受區塊範圍限制（D-008）：`try` 內的 `connect … as plc`，`finally` 也能用 `plc.coil[0]`。
- 名稱和變數共用同一個命名空間：同一個名稱不能既是裝置又是變數（`let`、`repeat … as`），也不能是 `error_kind` 等 `catch` 變數。
- MS1108 改成依裝置判定：依原始碼順序，在 `connect … as plc` 之前出現 `plc.hr[0]` 是 MS1108；預設裝置照舊。

共用連線（transport）：

- 端點相同的裝置共用同一個 transport：TCP 以 `(主機, port)` 判斷（主機不分大小寫，不做 DNS 解析；省略 port 視為 502），RTU 以埠名判斷（不分大小寫）。理由：一個序列埠只能開一次；很多 PLC 與 gateway 限制同時連線數，同一個端點開多條 TCP 連線可能被拒。
- 共用時，`baud`、`parity`、`stopbits`、`timeout` 必須一致，只有 `unit` 可以不同。位址字串沒有插值時由靜態檢查（MS1119），有插值時在執行期檢查（MS3207）。
- MS1119 只比對**不同名稱**的 `connect`：同一個裝置重新 `connect` 時換 `timeout` 是允許的（既有 script 會這樣寫），那時舊連線已經關閉，不算共用。
- `connect … as X` 的順序：先解除 `X` 原本的綁定（沒有其他裝置使用那個 transport 時就關閉它），再找同一端點已開啟的 transport：有就共用（不送任何封包），沒有就開新的。所以對同一個名稱再 `connect` 一次一定會重連，和現在一樣。
- 不寫 `as` 的 `connect` 就是重新綁定預設裝置，D-018 的「新的 `connect` 會關閉前一個連線」縮小成「關閉預設裝置原本的連線」。

連線狀態（延伸 D-044）：

- MS3103 關閉的是 **transport**：共用這個 transport 的所有裝置都變成未連線，之後讀寫是 MS3104，訊息附裝置名稱。
- 重新 `connect` 只恢復那一個名稱。例如 `meter` 斷線後重新 `connect … as meter`，COM3 會重新開啟，但 `inverter` 仍綁在已經關閉的舊 transport 上，要自己再 `connect` 一次。理由同 D-044 的「不自動重連」：哪一台在什麼時候重連，要寫在 script 裡，trace 才看得到。
- MS3102（逾時）照舊保留連線，只清空接收緩衝區。共用 RTU 埠時，一台沒回應不影響同一個埠上的其他台。
- `finally` 結束後關閉所有 transport。

執行順序：**不做並行**。所有讀寫依原始碼順序逐筆送出；`wait plc.hr[0] == meter.ir[0]` 的每次輪詢就是依序讀兩台。並行會讓 trace 的順序、斷點、Step、讀取快取都要重新定義，目前沒有需要。

讀取快取（D-015）：鍵加上裝置，變成 `(裝置, unit, 空間, 起始位址, 長度, 型別)`。

`catch`（使用者擔心會不會變太複雜）：

- **錯誤類別不變，不新增語法。** 不做 `catch comm(plc)` 這類依裝置過濾的寫法：類別 × 裝置的組合會變多，而且 `check` 類別（`wait` 逾時）本來就可能同時牽涉兩台，沒辦法歸給某一台。需要分辨時，在 `catch` 內用 `if error_device == "meter"`。
- 新增一個唯讀變數 `error_device`（String）：發生錯誤的 Modbus 交易屬於哪個裝置；預設裝置或和裝置無關的錯誤（`check`、`script`、`fail`）是 `""`。MS1114 一併涵蓋它。
- `retry` 的語意不變（回到 `try` 開頭）。真正變複雜的是「斷的是哪一台、要重連哪幾台」，這是多台裝置本來就有的問題，不是 `catch` 造成的。建議兩種寫法：

一、所有 `connect` 放在 `try` 開頭，任何一台斷線就全部重連。最簡單，適合幾台裝置一起完成同一件事（例如測試台）：

```
let failures = 0
try {
    connect tcp "192.168.1.10:502" timeout 2s as plc
    connect rtu "COM3" baud 19200 unit 3 timeout 500ms as meter
    let failures = 0
    loop {
        wait plc.di[0] == ON
        plc.hr[10]:f32 = meter.ir[0]:f32
        wait plc.di[0] == OFF
    }
} catch comm {
    let failures = failures + 1
    log "{error_device} 通訊失敗第 {failures} 次：{error_message}"
    if failures >= 10 {
        fail "連續 10 次通訊失敗，放棄"
    }
    delay 5s
    retry
}
finally {
    plc.coil[0] = OFF
}
```

二、可有可無的裝置用內層 `try` 包住，失敗時略過這一輪，不影響主要裝置：

```
loop {
    wait plc.di[0] == ON
    let v = 0.0
    try {
        let v = meter.ir[0]:f32
    } catch comm {
        log "電表沒回應，這一輪寫 0：{error_message}"
        delay 100ms
    }
    plc.hr[10]:f32 = v
    wait plc.di[0] == OFF
}
```

  第二種寫法的限制：電表若是 MS3103（斷線）而不是 MS3102（逾時），之後每一輪都是 MS3104。要讓它自己恢復，把 `meter` 的 `connect` 放進內層 `try`（每輪重連，序列埠開埠約需數十毫秒），或在內層 `catch` 內 `if error_code == "MS3104"` 時重新 `connect`（這個 `connect` 失敗時錯誤會往外傳）。文件要把這兩種寫法都寫進 cookbook。

靜態檢查：

| 代碼 | 嚴重度 | 規則 |
|---|---|---|
| MS1108 | Error | （擴充）依裝置判定：在該裝置的第一個 `connect` 之前讀寫它 |
| MS1114 | Error | （擴充）在 `catch` 內指定 `error_device` |
| MS1117 | Error | 裝置名稱錯誤：使用沒有任何 `connect … as` 宣告的名稱、與變數或 `catch` 變數同名 |
| MS1118 | Error | 檔案中所有 `connect` 都有名稱，卻使用了不加前綴的位址或 `unit` 陳述句（沒有預設裝置可用） |
| MS1119 | Error | 不同裝置的 `connect` 端點相同、設定卻不一致（`baud`、`parity`、`stopbits`、`timeout`）；只檢查沒有插值的位址字串與常數選項 |

執行期：

| 代碼 | 類別 | 意義 |
|---|---|---|
| MS3104 | `comm` | （擴充）訊息附裝置名稱：「裝置 meter 尚未連線」 |
| MS3207 | `script` | 執行期才知道端點（位址字串有插值）時，和共用同一個 transport 的裝置設定不一致 |

事件與顯示：

- `FrameSent` / `FrameReceived` 增加 `Device`（`string?`，預設裝置為 null）。
- CLI trace：有名稱的裝置在 `TX` / `RX` 後面加上 `[名稱]`；預設裝置照舊，既有的 golden trace 不變。
- `run --set`：`--set plc.hr[0]=5` 設定該裝置的初始值；不加前綴的設定預設裝置。
- log 檔（D-046）的 `TRACE` 行與 CLI trace 相同，加上 `[名稱]`。
- GUI：封包面板在有名稱的裝置的 TX 行右側顯示裝置名稱（預設裝置不顯示，所以只用預設裝置時畫面和以前一樣）；自動完成在運算式與行首列出裝置名稱，打 `plc.` 自動列出 `coil di hr ir`（行首只列可寫入的 `coil hr`），connect 選項後面列 `as`。
- 模擬裝置（`--sim` / GUI）：每個端點一個 FakeTransport，記憶體依 `(端點, unit)` 分開，才能模擬共用 RTU 埠的兩台裝置。預設裝置用 `unit` 切換時也一樣分開（現在所有 unit 共用一份），模擬才和真實的多台裝置一致。`showcase.mbs` 第 6 段寫入 unit 2 的值不再出現在 unit 1；它沒有 golden trace，實作時要確認它仍然跑得完。`--set` 不加前綴時設定預設裝置 `connect` 時的 unit。

使用者已確認：模擬裝置的記憶體依 unit 分開（含預設裝置）。

實作備註：

- 模擬裝置改由 `SimulatedNetwork`（Runtime/Transport）提供：它是 `ITransportFactory`，每次 `Create` 建立一個 `FakeTransport`，記憶體向它取 `(端點, unit)`；同一次執行內重新 connect 仍是同一份記憶體。`--set` 的初始值透過新的 `IDeviceBindingListener` 在裝置第一次 connect 時放進去（重新 connect 不再套用，保留 script 寫入的值）。CLI 在結束後提醒沒有套用的 `--set`（script 沒有連到那台裝置）。
- `FakeTransport()` 照舊所有 unit 共用一份記憶體（既有測試依賴這個行為）；`FakeTransport(Func<byte, FakeMemory>)` 依 unit 分開。
- GUI 的 `ITransportProvider.SimulatedDevice`（`FakeTransport`）改成 `Simulation`（`SimulatedNetwork`）。
- 行首的 ID 現在可能是裝置前綴，parser 要看到下一個 token 才知道不是 `.`；語法錯誤指回行首的 ID，訊息照舊是「未知的陳述句或關鍵字」（D-005）。
- 測試：`tests/ModScript.Language.Tests/MultiDeviceLanguageTests.cs`（語法、靜態檢查、格式化、自動完成）、`tests/ModScript.Runtime.Tests/MultiDeviceTests.cs`（共用連線、斷線、快取、模擬裝置、CLI、NModbus）、`tests/ModScript.Ui.Tests/MultiDeviceModelTests.cs`（封包面板）。

不做：

- 並行執行、每台各自的執行緒。
- 每台各自的 `option`（`byteorder`、`addressing` 仍是全域）。之後有需要時，可以考慮改成 `connect` 的選項（`connect … byteorder CDAB as plc`）。
- 動態名稱、裝置陣列、`use plc { }` 區塊（隱含的「目前裝置」和 `unit` 一樣容易讓人看錯）。
- 自動重連、連線狀態查詢（理由同 D-044）。

影響範圍：文法、AST（`ConnectStmt.Device`、`RegRef.Device`）、AstBuilder、Analyzer、Interpreter（裝置表、transport 參考計數、快取鍵）、FakeTransport、事件、CLI（trace、`--set`）、GUI（封包面板、自動完成）、Formatter（`as` 前後空白）、`skills/modscript/references/`（language、diagnostics、cookbook）、`docs/wiki`、SPEC 第 4、5、10 節。

## 迴圈

**D-050 `continue`**
依使用者要求新增。`loop` 內「這一輪條件不符就跳過」目前只能把剩下的陳述句整段包進 `if`，巢狀變深。

```
loop {
    wait di[0] == ON
    if ir[0] > 800 {
        log "超過上限，這一輪跳過"
        wait di[0] == OFF
        continue
    }
    coil[0] = ON
    wait di[0] == OFF
    coil[0] = OFF
}
```

語意：

- 結束這一次迭代，進入**最內層**迴圈（`repeat` / `while` / `loop`）的下一次迭代。`repeat` 的索引加一；`while` 重新判斷條件（也會檢查 `timeout`）。
- 和 `break` 一樣可以穿過 `if`、`try`、`catch`：`try` 內的 `continue` 讓 `try` 直接結束（不算錯誤，不進 `catch`）；`catch` 內的 `continue` 結束 `catch` 後進入下一次迭代。
- 迭代之間仍然至少間隔 1ms（D-017）。
- 不在迴圈內 → MS1107（訊息改成指出 `continue`；不另開代碼，規則和 `break` 完全相同）。`finally` 內可以用在 `repeat` 裡，和 `break` 一樣。
- MS2002（迴圈沒有會阻塞的陳述句）不考慮 `continue`：`loop { if x { continue }  delay 1s }` 在 `x` 一直成立時是忙碌迴圈，但這要看執行期的值，靜態檢查判斷不了；1ms 的最小間隔仍然有效。
- 不支援標籤（`continue outer`），理由同 D-044 不採用 goto。

影響：`continue` 成為保留字，既有 script 用它當變數名稱會變成語法錯誤。自動完成只在迴圈內列出（和 `break` 相同）；語法高亮加上 `continue`。

測試：`MultiDeviceLanguageTests`（語法、MS1107、自動完成）、`MultiDeviceTests`（`repeat`、`while`、`try` / `catch` 內的 `continue`）。

## 副程式

**D-051 副程式：`sub` / `return`**
SPEC 第 1 節把「使用者自訂函式、模組 import」列在 MVP 不做的範圍。D-049 加入多台裝置後，「同一段流程對不同裝置各做一次」只能複製貼上（裝置名稱不是值，不能放進變數），這是需要副程式最主要的理由。另外兩個用途：同一段「設定 → 等待 → 驗證」在 script 裡用好幾次；算一個值回來（連讀 N 次取平均）。

這一項只做**單一檔案內**的副程式；`include` / 模組另外決定（見最後的「不做」）。

設計原則：不能破壞「逐行高亮、單步、trace 對得上每一行」（SPEC 開頭）。所以呼叫本身必須是一行，不能藏在運算式裡。

```
connect rtu "COM3" baud 19200 parity E unit 3 timeout 500ms as inv1
connect rtu "COM3" baud 19200 parity E unit 5 timeout 500ms as inv2

sub start_inverter(dev, hz) {
    dev.hr[0] = hz * 100
    dev.coil[0] = ON
    wait dev.di[0] == ON timeout 3s else fail "變頻器沒有啟動"
}

sub avg_ir(dev, addr, n) {
    let sum = 0
    repeat n {
        let sum = sum + dev.ir[addr]
        delay 100ms
    }
    return sum / n
}

start_inverter(inv1, 15)
start_inverter(inv2, 20)
let a = avg_ir(inv1, 10, 5)

finally {
    inv1.coil[0] = OFF
    inv2.coil[0] = OFF
}
```

文法：

```
stmt       : ... | subDecl | callStmt | returnStmt ;
subDecl    : 'sub' name=ID '(' (ID (',' ID)*)? ')' block ;
callStmt   : call ;
returnStmt : 'return' expr? ;
primary    : ... | call ;
call       : name=ID '(' (expr (',' expr)*)? ')' ;
```

- `sub`、`return` 成為保留字。既有 script 用它們當變數名稱會變成語法錯誤。
- `call` 放進運算式的 `primary`，而不是只寫在 `let` 的文法裡：這樣 `if f(x) > 0` 能解析成功，再由靜態檢查給出清楚的訊息（MS1121），而不是難懂的語法錯誤。
- 行首的 `ID` 現在有三種可能：裝置前綴（`plc.hr[0]`）、呼叫（`f(`）、未知陳述句。看下一個 token 判斷；都不是時訊息照舊（D-005）。

呼叫的位置：

**呼叫只能出現在兩個地方**：單獨一行（`start_inverter(inv1, 15)`），或 `let` 的整個右邊（`let a = avg_ir(inv1, 10, 5)`）。其他位置（`if`、`wait`、`expect` 的條件、運算式的一部分、引數裡、插值 `{f(x)}`、寫入的右邊 `hr[0] = f(x)`）都是 MS1121。

理由：

- `wait f(x) > 3` 每次輪詢都要跑完一整個副程式，GUI 的「等待（橘）」、輪詢次數、最後值（D-033）都不知道該指哪一行。
- 讀取快取（D-015）的單位是「一個陳述句的一次求值」；運算式裡的呼叫會讓一次求值跨越很多行，快取範圍說不清楚。
- Step 停在運算式中間不合理；限制成一行一個呼叫，Step Into / Over / Out 的語意就很自然。

需要在條件裡用時，先 `let` 再判斷：

```
let v = avg_ir(inv1, 10, 5)
expect v < 900 else fail "平均值過高"
```

宣告：

- `sub` 只能寫在檔案最上層，不能放在區塊內或其他 `sub` 內（MS1125）。`finally` 仍然必須是檔案最後，寫在 `finally` 之後的 `sub` 和其他陳述句一樣是語法錯誤（MS1001）。
- 宣告位置不限，可以在呼叫之後（先呼叫、檔案後面才定義，像 G-code 把副程式放在主程式後面）。靜態檢查先收集所有 `sub` 再檢查呼叫。
- 執行時跳過 `sub` 宣告本身：不送 `LineEntered`。斷點設在 `sub` 那一行不會停（和設在註解行相同），要停在副程式裡就設在本體內的行。
- 名稱和變數、裝置名稱、`catch` 變數共用同一個命名空間；同名是 MS1120。同名的兩個 `sub` 也是 MS1120（沒有多載）。

範圍：

**副程式的本體只看得到自己的參數和區域變數**，看不到主程式或呼叫端的變數。

- 理由：D-008 的 `let x` 在外層已有 `x` 時會重新指定外層的 `x`。如果副程式看得到呼叫端的變數，裡面的 `let i = 0` 會悄悄改掉呼叫端的迴圈計數。隔離之後，副程式內的 `let` 一定是自己的區域變數。
- 參數是本體最外層的區域變數，可以用 `let` 重新指定（只影響自己）。本體內的區塊範圍照 D-008。
- 傳值：引數在呼叫時求值一次後複製進去；陣列也是複製。副程式改不到呼叫端的任何變數，要拿回結果就 `return`。
- 裝置名稱是全域的（D-049），本體可以直接用 `plc.hr[0]`，也可以用不加前綴的位址操作預設裝置。
- 錯誤變數（`error_kind` 等）只在本體內自己的 `catch` 裡有；呼叫端 `catch` 的錯誤變數看不到。
- 主程式的常數要用就當參數傳進去。全域常數（`const`）之後有需要再另外決定。

裝置參數：

參數在本體內被當成前綴使用（`dev.hr[0]`），它就是**裝置參數**；不需要另外標示型別。

- 裝置參數只能當前綴，或原樣傳給另一個副程式的裝置參數；拿來當值（`let x = dev`、`log "{dev}"`）是 MS1122。
- 判定會沿著呼叫傳遞：`sub a(d) { b(d) }` 而 `b` 的第一個參數是裝置參數，`a` 的 `d` 也是。靜態檢查以固定點計算。
- 呼叫端傳給裝置參數的必須是 `connect … as` 宣告的裝置名稱（或呼叫端自己的裝置參數）；傳一般運算式、或把裝置名稱傳給一般參數，是 MS1122。
- 名稱仍然是靜態的，只是在呼叫時才綁定，不違反 D-049「不做動態名稱」的理由：每一次呼叫用的是哪一台，看呼叫那一行就知道。
- 預設裝置沒有名稱，不能當引數傳。需要時就幫它加上 `as`。

`log` 要顯示是哪一台時，再傳一個字串參數（`start_inverter(inv1, "inv1", 15)`）。之後可以考慮讓插值支援 `{dev}` 顯示裝置名稱，第一版不做。

return：

- `return` 結束副程式，回到呼叫端的下一個陳述句。可以穿過本體內的迴圈、`if`、`try`、`catch`（`try` 內的 `return` 讓 `try` 直接結束，不進 `catch`；和 D-050 的 `continue` 相同）。
- `return expr` 帶回一個值。同一個 `sub` 裡所有 `return` 都要一致：全部帶值或全部不帶值，混用是 MS1123。
- 帶值的副程式稱為「有回傳值」：
  - 可以用在 `let x = f()`，也可以單獨一行呼叫（值丟掉，不警告；例如只為了讀取的副作用）。
  - 執行到本體結尾卻沒有 `return expr` → 執行期 MS3208（`script` 類別）。不做「所有路徑都有 return」的靜態分析。
- 沒有回傳值的副程式用在 `let x = f()` → MS1123。
- 主程式（最上層、`finally`）裡的 `return` → MS1123。要提早結束 script 用 `fail`，或把主流程包進迴圈用 `break`。

控制流程與錯誤：

- `break`、`continue` 不能穿過副程式邊界：本體內不在迴圈裡的 `break` / `continue` 是 MS1107，即使呼叫端在迴圈裡。
- `retry` 同理，只能回到本體內的 `try`；本體內不在 `catch` 裡的 `retry` 是 MS1116。
- 執行期錯誤（含 `fail`）照常往外傳：本體內沒有攔截時，一路傳到呼叫端的 `try` / `catch`，都沒有就是 script 失敗，進入 `finally`。呼叫端的 `retry` 會從 `try` 開頭重來，副程式也會從頭再被呼叫。
- `catch` 內的 `error_line` 是**錯誤實際發生的那一行**（可能在副程式本體內），不是呼叫那一行。
- 不允許遞迴（含間接遞迴）：呼叫圖有環就是 MS1124。這類 script 不需要遞迴，禁掉之後呼叫深度最多等於副程式的數量，不必處理堆疊溢位。

本體內不能用的陳述句：

`connect`、`option`、`unit` 不能出現在副程式本體內，巢狀的 `sub` 也不行（MS1125）；`finally` 寫在區塊內本來就是語法錯誤。

- `option`、`unit` 立即生效、影響之後所有陳述句（SPEC 4.7、D-018），放在副程式裡會把狀態帶回呼叫端，讀 script 的人看呼叫那一行看不出來。
- `connect` 放在副程式裡，裝置何時存在就要看呼叫順序，D-049 的靜態檢查（MS1108、MS1119）都要改成跨呼叫分析。重連的寫法照 D-044 / D-049，放在主程式的 `try` 開頭。

和既有靜態檢查的互動：

- **MS1111（finally 的限制）間接適用**：`finally` 呼叫的副程式（含間接呼叫）裡不能有 `loop`、`while`、沒有 timeout 的 `wait`、`retry`。錯誤標在副程式內違規的那一行，訊息附上是從 `finally` 第幾行呼叫的。只從主程式呼叫的副程式不受限制。
- **MS2002（迴圈沒有阻塞的陳述句）**：呼叫視為會阻塞，若被呼叫的副程式（含間接呼叫）本體內有任何會阻塞的陳述句。和現在一樣不看執行期的值（`if` 裡的阻塞陳述句也算）。
- **MS1108（connect 之前讀寫）**：呼叫那一行傳入的裝置引數照舊依原始碼順序檢查。本體內直接使用的裝置名稱不做 MS1108，因為呼叫時機靜態判斷不了；執行期照舊是 MS3104（尚未連線）。
- **MS1118**：本體內不加前綴的位址，在沒有預設裝置的檔案裡照舊是 MS1118。
- **MS2003（沒用到的變數）**：包含沒用到的參數。
- 讀取快取（D-015）：呼叫那一行的引數求值是一次求值（`let x = f(hr[0], hr[0])` 只讀一次）；本體內每個陳述句照舊各自求值。

執行控制與事件：

- **呼叫那一行像複合陳述句**（D-019）：`LineEntered` 與 `LineExited` 包住整個副程式的執行；本體內的陳述句照常送出自己的 `LineEntered` / `LineExited`，`Span` 是本體內的位置。
- `LineEntered` 與 `Paused` 增加 `CallStack`（`IReadOnlyList<CallFrame>?`，`CallFrame(Name, CallSite)`，由外到內；主程式為 null）。`LoopIterations` 只列**同一層**（同一個副程式本體或主程式）內的迴圈；呼叫端的迴圈圈數在副程式執行期間不變，GUI 照舊顯示在呼叫端的迴圈行上（D-033）。
- 執行期錯誤的 `Diagnostic` 增加 `CallStack`（同樣的 `CallFrame` 清單；預設是共用的空陣列，不影響 record 的相等比較）。錯誤離開副程式時，最內層的陳述句先補上當時的路徑。CLI 在診斷後面每一層多印一行：「呼叫路徑：第 18 行 start_inverter(inv1, 15)」；log 檔與 GUI 輸出面板在訊息後面加上「（呼叫路徑：第 18 行 start_inverter）」。
- `ExecutionControl`：
  - 現有的 `Step` 就是 **Step Into**（停在下一個陳述句，包含進入副程式）。
  - 新增 **Step Over**：停在下一個呼叫深度 ≤ 目前深度的陳述句。
  - 新增 **Step Out**：停在下一個呼叫深度 < 目前深度的陳述句；在主程式裡等同 Run。
  - 深度只算副程式呼叫，不算區塊：在 `repeat` 那一行 Step Over 仍然會進入迴圈內第一行，和現在的 Step 相同。
  - 斷點不看深度，設在副程式本體內的斷點每次呼叫都會停。
  - `finally` 期間不停下（D-021）不變，`finally` 呼叫的副程式也一樣。

CLI、GUI、編輯器：

- CLI trace：副程式本體內的行，原始碼文字前面依呼叫深度每層加 2 個空白；呼叫那一行照舊印出（含引數）。既有 examples 沒有 `sub`，golden trace 不變。log 檔（D-046）的 `TRACE` 行只有封包、`WAIT`、`RETRY`，不印陳述句，所以不變。
- GUI：
  - 執行中，呼叫那一行維持「執行中（黃）」，本體內正在執行的行也是黃色，所以畫面上看得到「從哪裡呼叫、現在在哪」。
  - 暫停時，狀態列顯示「停在 L5（單步，在 start_inverter 內，呼叫路徑：第 18 行 start_inverter）」；呼叫超過一層時列出完整路徑。第一版不做獨立的呼叫堆疊面板。
  - 快捷鍵照 Visual Studio：原本的「單步」（F10）改成 **Step Over**，另外加上「進入」（F11，Step Into）與「跳出」（Shift+F11，Step Out，只在暫停時可用）。沒有副程式的 script 裡 Step Over 和原本的單步完全相同，所以 F10 的行為對既有 script 不變。閒置時按 F10 或 F11 都是「以單步開始執行」。
  - `IScriptRunService.Step(StepKind)`：`Into`（預設）/ `Over` / `Out`。
  - 封包面板（D-032）不變：封包歸在實際送出它的那一行，雙擊跳到本體內的行。
  - 執行結束只留紅 / 灰行（D-033）：副程式內失敗時，失敗的那一行和呼叫那一行都標紅。
- 自動完成（D-045）：行首與 `let x =` 後面（`=` 之後還沒有內容時）列出副程式名稱；呼叫的引數位置照一般運算式列出（包含裝置名稱）。最上層列出 `sub`，副程式內列出 `return`、不列 `connect` / `unit` / `option`；副程式內的變數只列參數與本體自己的變數，`break` / `continue` / `retry` 只看本體自己的迴圈與 `catch`。D-045「不做函式簽章提示」維持不變。
- 語法高亮加上 `sub`、`return`。
- Formatter：`sub name(a, b) {`、呼叫的 `f(a, b)`：名稱與 `(` 相連，逗號後一個空白，括號內側不加空白。空行照既有規則（D-043），不強制在 `sub` 前後加空行。

診斷代碼：

| 代碼 | 嚴重度 | 規則 |
|---|---|---|
| MS1107 | Error | （擴充）副程式本體內的 `break` / `continue` 不在本體的迴圈內 |
| MS1111 | Error | （擴充）`finally` 間接呼叫的副程式違反 finally 的限制 |
| MS1116 | Error | （擴充）副程式本體內的 `retry` 不在本體的 `catch` 內 |
| MS1120 | Error | 副程式名稱錯誤：呼叫不存在的副程式、重複定義、和變數 / 裝置 / 參數 / `catch` 變數同名、同一個 `sub` 的參數重名、引數數量不符 |
| MS1121 | Error | 呼叫出現在單獨一行、`let` 右邊以外的位置 |
| MS1122 | Error | 裝置參數用錯：當成值使用，或呼叫時傳入的不是裝置名稱；裝置名稱傳給一般參數 |
| MS1123 | Error | `return` 用錯：在主程式或 `finally` 裡、同一個 `sub` 混用帶值與不帶值、`let x = f()` 的 `f` 沒有回傳值 |
| MS1124 | Error | 遞迴呼叫（含間接） |
| MS1125 | Error | `sub` 不在檔案最上層（在區塊、`finally`、另一個 `sub` 內）；副程式本體內使用 `connect`、`option`、`unit` |
| MS2005 | Warning | 定義了沒有被呼叫的副程式（只被沒有使用的副程式呼叫也算） |
| MS3208 | `script` | 有回傳值的副程式執行到結尾卻沒有 `return` |

不做（第一版）：

- **在運算式裡呼叫**：理由見「呼叫的位置」。之後若需要，可以另外加「純運算式函式」（本體只有一個運算式、不能讀寫裝置），它不涉及 Step 與快取。
- **`include` / 模組**：跨檔案後，`SourceSpan`、`Diagnostic`、行事件、斷點、GUI 高亮都要從「行號」改成「檔案 + 行號」，影響比副程式本身大。等確認有「多支 script 共用同一段」的需求再決定。
- 遞迴、巢狀定義、多載、預設參數、具名引數、傳參考。
- 看得到外層變數（閉包）、全域變數、`const`。
- 把預設裝置當引數傳、裝置陣列、插值顯示裝置名稱。
- 獨立的呼叫堆疊面板、Step Over 跳過整個迴圈。

影響範圍：

文法、AST（`SubDecl`、`CallStmt`、`CallExpr`、`ReturnStmt`；`LetStmt` 右邊可以是呼叫）、AstBuilder、Analyzer（副程式表、呼叫圖、裝置參數的固定點推論、MS1111 / MS2002 的間接檢查）、Interpreter（呼叫框架、隔離的範圍、`return` 的控制流程）、ExecutionControl（Step Over / Out、呼叫深度）、事件（`CallStack`）、Diagnostic（呼叫路徑）、CLI（trace、診斷輸出）、GUI（狀態列、Step 按鈕、行狀態、自動完成、語法高亮）、Formatter、`skills/modscript/references/`（language、diagnostics、cookbook）、`docs/wiki`、新增範例 `examples/subroutines.mbs`（含 golden trace）、SPEC 第 1、4、5、8、10 節。

使用者已確認（2026-12-14）：

1. 關鍵字用 `sub`（另一個選擇是 `def` 或 `func`）。
2. 呼叫只限單獨一行與 `let` 右邊。
3. 副程式看不到主程式的變數（包括「只讀」也不行）。
4. 本體內禁止 `connect` / `option` / `unit`。
5. 先不做 `include`。

實作備註：

- `SubTable`（Language）：最上層的 `sub`、每個 `sub` 的裝置參數（固定點推論）、呼叫關係。Analyzer 與 Interpreter 共用，裝置參數的判定才會一致。
- Interpreter：呼叫時建立新的 `Scope`（沒有 parent）、新的 `LoopIterations`、裝置參數 → 裝置名稱的對照表；`RegRef.Device` 是裝置參數時，讀寫前換成呼叫時傳入的裝置。`Flow.Return` 和 `Retry` 一樣穿過迴圈、`if`、`try`、`catch`，回到 `Invoke`。
- GUI 的 `LineStateTracker`：副程式本體的迴圈鏈從本體自己算起，和 `LoopIterations` 一致。
- 測試：`tests/ModScript.Language.Tests/SubroutineLanguageTests.cs`（語法、靜態檢查、格式化、自動完成）、`tests/ModScript.Runtime.Tests/SubroutineTests.cs`（執行、裝置參數、return、錯誤與呼叫路徑、Step Over / Into / Out、trace）、`tests/ModScript.Ui.Tests/SubroutineUiTests.cs`（行狀態、狀態列、Step 命令）。

## 時間

**D-052 經過時間 `elapsed`、Duration 換成數字、`wait … for`**
時間長度已經有了（`Duration`：`500ms`、`5s`、`2m`、`1h`，可以加減、乘除數字、互相比較），但 script 裡**量不到時間**：`wait` 只能設上限，不知道實際等了多久；`delay` 不準時，`loop` 裡「每分鐘做一次」只能數圈數；「條件要連續成立 10 秒」只能用迴圈加計數硬寫。這三種是 Modbus 測試與監看最常見的時間需求：

1. 量測：送出命令後裝置多久回應、一段流程跑了多久，超過就算不通過。
2. 週期：`loop` 裡每秒讀一次、每分鐘才寫一次彙總。
3. 持續成立：壓力穩定 10 秒、訊號去彈跳（PLC 的 TON 計時器）。

這一項只做三件小事，不加新的型別：

```mbs
coil[0] = ON
let t0 = elapsed
wait di[0] == ON timeout 5s else fail "沒有回應"
let dt = elapsed - t0
hr[200] = dt / 1ms                      // 回應時間（毫秒）寫給 PLC
expect dt < 2s else fail "回應太慢：{dt}"

wait ir[0] > 500 for 10s timeout 2m else fail "壓力沒有穩定"
```

`elapsed`：

- 內建的唯讀值，型別是 Duration：從 script 開始執行（`ScriptStarted`）到現在經過的時間。
- 叫 `elapsed` 而不是 `now`，避免讓人以為是牆上時間。用單調時鐘（Interpreter 現有的 `Stopwatch`），不受系統改時間影響；起點和 CLI trace 每行前面的 `[  1.234s]` 相同（都是 script 開始的時候）。
- **取到整數毫秒**（捨去）。不然印出來是 `1234.568ms`（`FormatDuration` 依值印出，見 Values.cs），也沒有意義：Modbus 交易本身就是毫秒等級。
- 暫停的時間也算進去，和 SPEC 8.2「`delay` 與 `wait` 在 Pause 時照常計時」一致。所以單步除錯時量到的時間沒有意義；文件要寫明。
- `finally` 裡照常可用，繼續累加，不歸零。副程式裡也可以用（它不是變數，D-051 的範圍隔離不影響）。
- 每次求值都重新取時間，沒有快取。同一個陳述句裡寫兩次 `elapsed` 可能差幾毫秒；要比較就先 `let`。
- `elapsed` 成為**保留字**：`let elapsed = 1` 是語法錯誤（MS1001）；既有 script 用它當變數名稱要改名。

Duration 換成數字：

- 新增 **Duration ÷ Duration → Int**，捨去小數（和 `Int / Int` 的整數除法相同，SPEC 6.1）。`dt / 1ms` 是毫秒數、`dt / 1s` 是秒數。除數是 0 → 照舊 MS3203「除以 0」。
- 結果固定是 Int，靜態檢查才判斷得出型別；要小數就寫 `(dt / 1ms) / 1000.0`。
- 數字換成 Duration 本來就能寫：`hr[0] * 1ms`。
- 理由：寫進暫存器、和 PLC 的設定值比較都要數字；Duration 不能直接寫進暫存器（SPEC 6.2 的寫入規則只收數值）。
- 不做 `Duration % Duration`、`Duration` 直接寫入暫存器的隱式轉換（單位不明）。

`wait 條件 for 時間`：

```text
wait cond [for T] [every T] [timeout T] [else fail "msg"]
```

- 條件要**連續**成立 `for` 的時間才算過。第一次輪詢看到成立就開始計時；之後任何一次輪詢看到不成立，就重新計時。
- 只能在輪詢的時間點觀察：兩次輪詢之間短暫不成立看不到。要更細就縮短 `every`；文件要寫明。
- 計時到期前的最後一次等待縮短為剩餘時間（和 D-016 的逾時處理相同），到期時再輪詢一次，仍成立才算過。所以 `for 10s every 3s` 會在 0、3、6、9、10 秒輪詢。
- `timeout` 是從 `wait` 開始算的**總時間**，不是成立之後的時間。持續成立還沒滿就逾時 → 照舊 MS3003（wait 逾時），訊息加上「最長連續成立 X」。
- `for 0ms` 等同沒寫 `for`。
- 子句順序照文法固定為 `for`、`every`、`timeout`、`else`（和現在的 `every` 在 `timeout` 前面一樣，formatter 不重排）。
- 沒有 timeout 的 `wait … for` 仍然是「沒有 timeout 的 wait」：`finally` 裡不能用（MS1111）。

靜態檢查：

| 代碼 | 嚴重度 | 規則 |
|---|---|---|
| MS1109 | Error | （擴充）`for` 的值不是 Duration |
| MS1126 | Error | `wait … for T timeout U`，兩者都能在編譯期判定且 `T > U`：永遠不會成功 |

`elapsed` 不需要新的代碼：不能指定是語法錯誤；型別錯誤照既有的型別檢查（例如 `elapsed + 1`）。

事件、CLI、GUI：

- `LineWaiting` 增加 `Held` 與 `HoldFor`（都是 `TimeSpan?`）：有 `for` 時分別是目前已連續成立的時間（不成立為 0）與要求的時間；沒有 `for` 為 null。CLI 與 GUI 要顯示「/ 10s」，`for` 的值可能是運算式，所以由事件帶出求值後的值。
- 「已成立」的時間是量到的值，不會剛好是整數：1 秒以上顯示到 0.1 秒（`6.1s`），不到 1 秒顯示整數毫秒（`450ms`），捨去（`ValueFormatter.FormatMeasured` / `FormatHeld`）。
- CLI trace 的 `WAIT #3 612` 在有 `for` 時變成 `WAIT #3 612（已成立 6s / 10s）`。既有 examples 沒有 `for`，golden trace 不變。
- GUI 的 `wait` 行內資訊（D-033）同樣加上「已成立 6s / 10s」。
- 封包面板的 wait 群組摘要（D-032）也加上「已成立 …」；log 檔（D-046）的 `TRACE` `WAIT` 行和 CLI trace 相同。
- 自動完成：運算式位置列出 `elapsed`（和 `ON`、`true` 等常數一起）；`wait` 條件後面列出 `for`（和 `every`、`timeout` 一起）。語法高亮把 `for` 當關鍵字、`elapsed` 當常數。

不做：

- **時間戳記 / 日期型別**：要處理格式化、時區、日期運算，而語言刻意不做格式字串。log 檔和 GUI 輸出每一行本來就有時間。要把日期時間寫進 PLC 的時鐘時，再考慮加 `clock_hour` 這類整數值，不做完整的日期型別。
- **Timer 物件**（`timer t`、`t.start`、`t.done`）：`let t0 = elapsed` 加減法就涵蓋了，多一種東西要多解釋它的生命週期、暫停與範圍（副程式看不到外面的變數）。
- **整段流程的逾時**（`try timeout 30s { … }`）：要能中斷裡面進行中的 `wait` / `delay`，是另一件事，有需要再決定。
- 暫停時停止計時（`elapsed`、`delay`、`wait` 一起改）：要一起改 SPEC 8.2，第一版不做。
- Duration 顯示成 `1h2m3.456s` 這種組合格式：會改變既有輸出，不在這一項。
- 換成 `TimeProvider` 讓測試可以控制時間：測試照既有的 `wait` / `delay` 測試，用短時間與「至少 / 至多」判斷。

影響範圍：

文法（`elapsed` 原子運算式、`waitStmt` 加 `('for' expr)?`）、AST（`ElapsedExpr`、`WaitStmt.HoldFor`）、ConstEval（Duration ÷ Duration，供 MS1126 等編譯期判定）、AstBuilder、Analyzer（型別、MS1109、MS1126）、Interpreter（`elapsed`、`wait … for`）、Operations（Duration ÷ Duration）、事件（`LineWaiting.HeldFor`）、CLI trace、GUI 的 wait 資訊、自動完成、語法高亮、`skills/modscript/references/`（language、diagnostics、cookbook：量測回應時間、週期工作、等待穩定）、`docs/wiki`、SPEC 第 4、5、6.1、8.3 節。

測試：語法與靜態檢查（保留字、MS1109、MS1126、型別）、Duration ÷ Duration、`elapsed` 單調遞增且取整數毫秒、`wait … for` 的重新計時與逾時訊息（FakeTransport 的 `BeforeRequest` 依輪詢次數改值）、CLI trace 與 GUI 的「已成立」顯示。

使用者已確認（2026-12-14）：以下 5 點照草案。

1. 名稱用 `elapsed`（另一個選擇是 `uptime` 或 `now`），並且成為保留字。
2. 暫停的時間算進 `elapsed`。
3. Duration ÷ Duration 固定得到 Int（捨去小數）。
4. 持續成立用 `wait … for T`（另一個選擇是 `hold T`；`for` 成為保留字，以後就不能拿來當迴圈的關鍵字）。
5. 不做時間戳記 / 日期型別與 Timer 物件。

實作備註：

- `elapsed` 用 Interpreter 既有的 `_clock`（`RunAsync` 開始時啟動的 `Stopwatch`），捨去到整數毫秒。
- `wait … for`：`trueSince` 記下這一段連續成立從何時開始（`wait` 自己的 `Stopwatch` 時間，取每次輪詢**讀取之前**的時間，第一次輪詢算 0，和 `timeout` 同一個起點；取讀取之後的話，第一次讀取較慢時 `for T timeout T` 會差一點點而逾時），不成立就清掉；下一次等待取 `every`、到期剩餘時間、逾時剩餘時間三者最小的。`for` 是 0 或負值時等同沒寫。
- 測試：`tests/ModScript.Language.Tests/TimeLanguageTests.cs`（語法、型別、MS1109、MS1126、自動完成）、`tests/ModScript.Runtime.Tests/TimeTests.cs`（`elapsed`、Duration ÷ Duration、`wait … for` 的重新計時與逾時訊息、trace）、`tests/ModScript.Ui.Tests/TimeUiTests.cs`（行狀態與封包面板的「已成立」）。

## 常數

**D-055 全域常數 `const`**
新增 `const 名稱 = 運算式`，給狀態碼、模式值、設定點、時間這類固定的值取名字，取代散在 script 各處的數字（例如 `if hr[7] == 100`）。

```
const MODE_STOP = 0
const MODE_RUN = 100
const SETTLE = 500ms

if hr[7] == MODE_RUN {
```

位置與範圍：

- **只能寫在檔案最上層**（不能放在區塊、`finally` 或 `sub` 內），否則是 MS1127。
- **整個檔案都看得到**：主程式、`finally`、**副程式本體**都可以用（D-051 的副程式看不到主程式的變數，但看得到常數），而且不限宣告之前或之後的行。理由：值在 script 開始前就固定，用在哪一行都一樣；和 `sub` 一樣可以寫在任何位置。慣例是寫在檔案開頭。
- 值在 script 開始前依原始碼順序算好；`const` 那一行本身不執行（和 `sub` 宣告一樣），不會停在斷點、不會有行進入 / 離開事件。

值：

- 必須是**常數運算式**：字面值（整數、浮點數、布林、時間、沒有插值的字串）、陣列字面值、運算子，以及**前面已宣告的常數**。不能讀位址、不能用變數、`elapsed`、呼叫副程式、字串插值（MS1127）。
- 只能引用前面的常數，所以不會有循環定義。
- 算不出來（型別不符、整數溢位、除以 0）是 MS1127。
- 值的型別就是運算結果的型別（Int、Float、Bool、Duration、String、Array），和一般的值完全相同，不是新的型別：`hr[7] == MODE_RUN` 就是 Int 和 Int 比較。

名稱：

- 和變數、裝置、副程式、參數、`catch` 錯誤變數共用同一個命名空間。
  - 常數重複、和裝置 / 副程式同名、用錯誤變數的名稱：MS1127。
  - `let 常數名 = …`、`repeat … as 常數名`：MS1128（常數不能重新指定）。
  - 副程式參數和常數同名：MS1120（和其他參數名稱衝突相同）。
- 名稱沒有大小寫規定；建議全大寫加底線，一眼看得出是常數。
- 宣告了但沒有用到：MS2003 警告（和變數相同的代碼，訊息寫「常數」）。

靜態檢查會把常數代入：位址範圍（`hr[BASE + 200]` 照樣檢查 MS1105）、`wait … for` 和 `timeout` 的比較（MS1126）、`while` 條件永遠成立（MS2001）、時間型別（`delay SETTLE` 是時間）都會用常數的值。

不做：

- `enum`：一組有名字的常數加上反查名稱（`log` 印出名字）。之後真的需要再另外決定；到時候可以定義成一組 const 加上反查，不做新的型別。
- `connect` 的選項值（`timeout`、`baud`…）與 `option` 的值仍然只能寫字面值（文法是字面值或名稱，名稱給 `parity N` 用）。連線位址可以用字串插值帶入常數：`connect tcp "{PLC}"`。
- 區域常數（區塊或副程式內的 `const`）、常數字串插值。

實作備註：

- 文法：`constStmt : 'const' ID '=' expr`，AST 是 `ConstDecl`。
- Analyzer 先收集最上層的 `const` 並依序算出值（`ConstEval` 加上常數查詢、字串與陣列），之後的檢查都可以用；直譯器在主程式開始前用自己的運算算出值，變數查不到時再查常數。
- 自動完成：檔案最上層的行首列出 `const`；運算式位置列出常數（種類「常數」）；`const X = ▌` 只列常數與 `ON`、`OFF`、`true`、`false`。語法高亮把 `const` 當關鍵字。
- 範例：`examples/reconnect_monitor.mbs` 的狀態碼與失敗次數上限改成常數。

## GUI 版面

**D-053 封包面板移到下方分頁**
原本封包面板在編輯器右邊（佔約 2/5 寬），輸出與問題在下方分頁。改成封包成為下方的第二個分頁：「輸出 · 封包 · 問題」，下方區塊佔滿整個寬度。編輯器右邊仍保留一欄（可拖曳分隔線調整寬度），目前是空的，留給之後規劃的功能。（這一欄後來由 D-056 拿掉。）

理由：

- 封包、輸出、問題都是「執行或檢查的結果」，放在同一個區塊切換，比分在兩處好找；封包放在全寬的下方區塊，長的 TX/RX 行比較不會被截斷。
- 左右兩欄的版面保留：右邊那一欄之後要放其他功能，先留位置，之後加功能時版面不用再大改。
- 代價：輸出和封包不能同時看。執行開始時照舊切到「輸出」；要看封包時切到「封包」分頁。

實作備註：

- 分頁索引用 `MainViewModel.OutputTab`、`PacketsTab`、`ProblemsTab`；靜態檢查或格式化失敗時切到「問題」。
- 分頁沒顯示時新增的項目不會捲動；切到「輸出」或「封包」時捲到最新一筆（封包要「自動捲動」勾選）。
- 下方區塊預設約佔 3/10 高度；版面由 D-054 的 Dock 建立。
- snapshot 模式（D-038）加上 `--tab output|packets|problems`；`docs/images/` 的截圖重新產生。
- 測試：`tests/ModScript.Ui.Tests/MainWindowTests.cs`（編輯器寬度與封包分頁的位置、切換分頁時捲到最新一筆）、`MainViewModelTests.cs`（切到「問題」分頁）。

**D-054 主要區域改用 Dock 停靠版面**
主要區域（編輯器、右邊保留欄〔D-056 拿掉〕、下方「輸出 · 封包 · 問題」）改用 [Dock](https://github.com/wieslawsoltes/Dock)（`Dock.Avalonia`、`Dock.Model.Mvvm`、`Dock.Avalonia.Themes.Fluent`，12.2.0，MIT）排版，取代原本的 Grid + GridSplitter + TabControl。版面和 D-053 相同。

理由：

- 右邊保留欄之後要放更多面板；用 Dock 之後，新增面板只要多一個 dockable，面板可以拖曳到其他位置停靠，不用每次改 Grid。
- 套件相容：要求 Avalonia ≥ 12.2.0、CommunityToolkit.Mvvm ≥ 8.4.0，和專案相同。**不用 `Dock.Model.ReactiveUI`**：它依賴 ReactiveUI 28，和專案的 20.2 衝突。
- 外觀用 Dock 的 Fluent 主題原樣（`<DockFluentTheme />`），不對應我們的顏色：分頁、標題列和分隔線的配色和工具列、編輯器標題列不完全一致，可以接受，也省掉兩份顏色同步。深淺色跟著 `RequestedThemeVariant` 切換。
- 代價：Dock 大約每月發 2–3 版、主要一人維護，升 Avalonia 要等它跟上；工具分頁固定在面板底部（Dock 的範本寫死，樣式蓋不掉）。

範圍（先不做）：浮動視窗、釘選 / 自動隱藏、關閉面板、儲存與還原版面。所有面板都設 `CanFloat`、`CanPin`、`CanClose` 為 false；這些功能要開放時再另外評估（Dock 有幾個相關的已知問題：版面序列化產生器、還原後自動隱藏分頁不顯示、浮動視窗不會關）。

實作備註：

- `src/ModScript.Ui/Docking/MainDock.cs`：`MainDockFactory` 建立版面，並雙向同步 `MainViewModel.SelectedBottomTab` 和目前開著的下方面板、檔名與問題數到分頁標題。`PaneViewLocator` 把面板對應到 `Views/Panes/` 的畫面；面板的 DataContext 是 `MainViewModel`，綁定和原本相同。
- 清單面板掛上視覺樹時捲到最新一筆（`PaneScroll`）：Dock 切換分頁時會重新掛上面板，所以不需要分頁切換事件。
- 編輯器面板掛上時才接上 `EditorViewModel`，並告訴主視窗目前的編輯器（F9、Ctrl+Shift+F、狀態列游標位置用）。Dock 移動編輯器時沿用同一個控制項。快捷鍵仍掛在主視窗。
- 測試：面板在 Dock 的範本裡、而且延後建立，不能用 `window.FindControl`；用 `TestSupport.Find<T>` 在視覺樹裡等到控制項出現。`MainWindowTests.EditorMovedToAnotherDock_KeepsEditorBehavior` 用 Dock 的 API 把編輯器移到下方的分頁群組，確認 F9 與游標位置仍正常。`ThemeTests` 檢查 `Views/Panes/` 用到的 `DynamicResource` 都在色彩字典裡。

**D-056 拿掉編輯器右邊的保留欄**
D-053 在編輯器右邊留了一欄（約佔上方寬度的 2/5）給之後的功能，但一直是空的。拿掉之後編輯器佔滿上方寬度，下方仍是「輸出 · 封包 · 問題」。

理由：

- 空的一欄佔掉 4 成寬度，編輯器只剩 6 成，長的陳述句（`wait … for … every … timeout … else fail "…"`）容易超出畫面。
- 當初保留位置是怕之後加面板時版面要大改。改用 Dock（D-054）之後，新增面板只要在 `MainDockFactory.CreateLayout` 多建一個 `ToolDock`，不需要預先留位置。
- 之後最可能放在右邊的是變數監看（暫停時列出目前看得到的變數與常數），到時候再另外決定。

實作備註：`MainDockFactory` 拿掉 `Side` 面板與 `SideDock`，編輯器的 `DocumentDock` 和下方的 `ToolDock` 直接放在同一個垂直的 `ProportionalDock`（約 7 : 3）。測試改成檢查編輯器佔滿寬度、沒有保留欄；移動編輯器的測試改移到下方的分頁群組。截圖重新產生。

**D-057 編輯器的 `#region` 摺疊**
GUI 編輯器可以摺疊 `#region` / `#endregion` 包住的區段，和 Visual Studio 的 C# 相同。只做 `#region`，不摺 `{ }` 區塊。

語法：標記是一般的註解，語言、CLI、formatter 都不認得它們，舊的 script 不受影響。

- 一行去掉前面的空白後是 `#region 名稱`（或 `// #region 名稱`）開始，`#endregion`（或 `// #endregion`，後面可以有文字）結束。`#region` 後面要接空白或行尾：`#regions`、`#region1` 不算。行尾註解（`hr[0] = 1 // #region`）不算。
- 可以巢狀，依出現順序配對。沒有配對的標記忽略，不產生區段，也不產生診斷（不改語言就沒有地方報）。
- 摺起來時顯示區段名稱；沒有名稱時顯示 `#region`。

行為：

- 開檔、新檔時全部展開；摺疊狀態不記住（不寫檔、不寫 `settings.json`）。
- 格式化（D-043）與復原格式化會整份換掉文字：區段數量不變時，依順序保留摺疊狀態。
- 跳到藏起來的行（問題、輸出、封包雙擊，執行失敗時跳到錯誤行，「跟隨執行」捲動）時，展開藏住它的區段；停在藏起來的行（斷點、單步）時也展開。游標移進摺起來的區段時展開（AvaloniaEdit 內建）。
- 摺起來的區段裡：有斷點時，那一行的斷點欄畫空心圓；有錯誤或警告時，區段名稱底下畫波浪線；執行中的行在裡面（沒有勾「跟隨執行」）時，行高亮、徽章與箭頭畫在摺起來的那一行。
- 執行中（唯讀）仍可以摺疊 / 展開。

實作備註：`ModScript.Ui.Core.Models.RegionScanner` 找出區段（純文字，不需要 parser）；`src/ModScript.Ui/Editor/RegionFolding.cs` 用 AvaloniaEdit 的 `FoldingManager`，文字改變後在下一個 dispatcher 週期重新掃描，`EditorViewModel.TextLoaded` 時清掉。摺疊欄的顏色用 `FoldingMargin` 的可繼承附加屬性設在 TextArea 上，跟著深淺色切換。測試：`RegionScannerTests`、`RegionFoldingUiTests`。

**D-058 指定陳述句 `x = …`**
除了 `let x = …`，也可以用 `x = …` 改變數的值（`i = i + 1`）。習慣其他語言的人第一次幾乎都會這樣寫，原本是語法錯誤。

規則：

- `x = …` 只能指定**已經宣告**的變數：`let` 宣告的、`repeat … as` 的計數變數、副程式的參數（範圍規則同 D-008）。名稱還沒宣告 → MS1101（「第一次指定請用 let」）。所以打錯字的 `lgo = 1`、`cuont = count + 1` 仍會被抓到，不會默默多一個變數。
- 外層有同名變數時改外層的，和 `let` 重新指定相同；`x = …` 不會在區塊裡宣告新變數。
- 不能指定的對象和 `let` 相同：常數 MS1128、catch 內的錯誤變數 MS1114、裝置參數 MS1122。
- 右邊可以整個是副程式呼叫：`x = f(…)`（D-051 的呼叫位置規則加上這一種），沒有回傳值的副程式同樣是 MS1123。
- `let x = …` 照舊可以重新指定，舊的 script 不受影響。文件改成：宣告用 `let`，改值用 `x = …`。
- 不加 `+=`、`-=`、`++` 這類寫法；寫了仍是 MS1001，訊息提示改寫成 `x = x + …`（D-005）。
- 位址寫入 `hr[0] = 1`、`plc.hr[0] = 1` 不變。行首的名稱後面接 `=` 是指定，接 `.` 是裝置前綴，接 `(` 是呼叫，parser 看第二個 token 就分得出來。

為什麼可以接受：原本只用 `let` 的理由之一是行首的名稱一定是打錯字或裝置前綴。現在行首的名稱也可以是指定，但指定的對象必須已經宣告，打錯字仍然是錯誤（只是從語法錯誤變成 MS1101）。另一個理由「位址寫入和改變數一眼分得出來」仍然成立：位址寫入的左邊一定是 `coil`/`hr`（或 `裝置.coil`/`裝置.hr`）加 `[…]`。

實作備註：文法新增 `assignStmt : ID '=' expr`；AST 沿用 `LetStmt`，`IsAssignment = true`，執行與 `let` 相同，Analyzer 多檢查名稱已宣告。補全：行首列出看得到的變數，`x = ▌` 和 `let x = ▌` 一樣。

**D-059 不鎖 SDK 版本**
拿掉 `global.json`，只用各專案的 `TargetFramework`（`net10.0`）決定 .NET 版本。原本鎖 SDK 10.0.401（D-039），只裝其他版本 SDK（例如只有 .NET 11）的電腦無法建置。現在 .NET SDK 10 以上都可以建置；執行與測試仍需要 .NET 10 runtime。C# 語言版本跟著 `net10.0`，不隨 SDK 改變。

**D-060 formatter 保留中間的空行**
修改 D-043：只移除檔案開頭與結尾的空行，中間的空行（連續空行、區塊開頭與結尾的空行）原樣保留，只含空白的行變成空行。原本會把連續空行壓成一行，並移除區塊開頭與結尾的空行；但空行不影響語意，常是使用者刻意用來分段的，格式化不該刪掉。代價是 `fmt --check` 不再抓多餘的空行。
