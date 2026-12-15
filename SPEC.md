# ModScript 規格書

ModScript 是一個用來操作 Modbus 裝置的腳本語言與執行器。
目標體驗類似 G-code 執行器：**逐行執行、逐行高亮、可單步、可下斷點、可隨時停止**，並且每一行都能看到它產生的 Modbus 封包。

> 給 Claude Code：本文件是唯一的規格來源。實作時若發現規格矛盾或缺漏，先在 `docs/decisions.md` 記錄問題與採用的做法，不要默默偏離規格。依第 9 節的里程碑順序實作，每個里程碑完成條件都要有對應測試。

---

## 1. 範圍

### 要做
- 語言：連線、讀寫 coil / discrete input / input register / holding register、變數、運算式、`wait`、`delay`、`expect`、`log`、`if`、`repeat`、`while`、`loop`、`break`、`continue`（D-050）、`finally`、副程式 `sub` / `return`（D-051）、經過時間 `elapsed` 與 `wait … for`（D-052）、全域常數 `const`（D-055）
- 傳輸：Modbus TCP、Modbus RTU（serial）
- 執行器：逐陳述句執行、執行事件（行進入/離開、封包、log）、Run / Step / Pause / Stop、斷點
- 工具：CLI 執行器（含 trace 輸出）、之後的 GUI（逐行高亮 + 封包面板）

### 不做（MVP）
- 模組 import（單一檔案內的副程式已實作，見 docs/decisions.md D-051）
- `try/catch`（之後依使用者要求實作，見 docs/decisions.md D-044）
- 多個同時連線
- 自動合併相鄰位址的讀取
- Modbus slave（伺服端）模式

---

## 2. 技術選型

| 項目 | 選擇 |
|---|---|
| 語言 / 平台 | C# / .NET 8 |
| Parser | ANTLR 4（`Antlr4.Runtime.Standard`，build 時用 `Antlr4BuildTasks` 產生） |
| Modbus 傳輸 | 抽象成 `IModbusTransport`；MVP 實作用 NModbus（MIT）。HSL Communication adapter 之後再加 |
| 測試 | xUnit；runtime 測試使用記憶體內的 `FakeTransport`，整合測試使用 NModbus 的 in-process TCP slave |
| 檔案副檔名 | `.mbs` |
| 編碼 | UTF-8，換行接受 `\n` 與 `\r\n` |

---

## 3. 專案結構

```
ModScript.sln
src/
  ModScript.Language/        語法、AST、語意檢查（不依賴任何 Modbus 套件）
    Grammar/ModScript.g4
    Ast/                     AST 節點（record），每個節點帶 SourceSpan
    AstBuilder.cs            ANTLR visitor → AST
    Analyzer.cs              靜態檢查
    Diagnostics.cs           Diagnostic(Severity, Code, Message, SourceSpan)
  ModScript.Runtime/
    Interpreter.cs
    ExecutionControl.cs      Run / Step / Pause / Stop / 斷點
    Values.cs                執行期值型別
    Events.cs                執行事件
    Transport/IModbusTransport.cs
    Transport/NModbusTransport.cs
    Transport/FakeTransport.cs
  ModScript.Cli/             modscript check / run
  ModScript.Ui/              （M6 再建立）
tests/
  ModScript.Language.Tests/
  ModScript.Runtime.Tests/
examples/                    範例腳本，也作為 golden test 輸入
docs/decisions.md            實作過程的決策紀錄
```

`ModScript.Language` 不可以引用 ANTLR 以外的外部套件，AST 不可以暴露 ANTLR 型別。

---

## 4. 語言

### 4.1 範例

```
connect tcp "192.168.1.10:502" unit 1 timeout 1s
option byteorder = CDAB

coil[0] = ON                       // FC05
hr[100] = 1234                     // FC06
hr[200]:f32 = 3.14                 // FC16，2 個暫存器
hr[300..303] = [1, 2, 3, 4]        // FC16

let speed = ir[10]:i32             // FC04
log "speed = {speed}"

wait hr[100].3 == 1 every 100ms timeout 5s else fail "start bit 沒起來"
delay 500ms
expect di[5] == ON else fail "門沒關"

repeat 10 as i {
    hr[400 + i] = i * 10
    if ir[20] > 900 {
        log "超過上限"
        break
    }
}

loop {
    hr[0] = hr[0] + 1
    delay 1s
}

finally {
    coil[0] = OFF
}
```

### 4.2 詞法

- **一行一個陳述句**，以換行結束。不使用 `;`。
- 區塊 `{` 必須和它的陳述句在同一行；`else` 必須和前一個 `}` 在同一行（`} else {`）。
- 註解：`//` 或 `#` 到行尾。
- 數字：`123`、`0x00FF`、`3.14`、負數用一元 `-`。
- 時間：`500ms`、`5s`、`2m`。
- 字串：`"..."`，支援 `\"`、`\\`、`\n`；`{expr}` 為插值（見 4.6），`{{`、`}}` 為大括號本身。
- 布林：`ON` / `OFF` / `true` / `false`（`ON` ≡ `true`）。
- 關鍵字不可作為變數名稱。

### 4.3 位址

| 寫法 | 位址空間 | 讀取 | 寫入 |
|---|---|---|---|
| `coil[n]` | 0x 線圈 | FC01 | FC05（單點）/ FC15（範圍） |
| `di[n]` | 1x 離散輸入 | FC02 | 唯讀 |
| `ir[n]` | 3x 輸入暫存器 | FC04 | 唯讀 |
| `hr[n]` | 4x 保持暫存器 | FC03 | FC06（單一 u16/i16）/ FC16（其他） |

修飾：
- `[a..b]`：範圍（含 a、b）。讀取得到陣列，寫入使用 FC15 / FC16。
- `.k`：暫存器內第 k 個 bit（0–15）。只能用在 `hr`、`ir`。
- `:type`：`u16`（預設）、`i16`、`u32`、`i32`、`f32`、`f64`。只能用在 `hr`、`ir`。

索引預設為 **0-based 協定位址**（`hr[100]` 就是封包中的 100）。
`option addressing = one_based` 時，`hr[1]` 代表協定位址 0。

範圍與型別並用時，`hr[0..3]:f32` 表示 2 個 f32（共 4 個暫存器），範圍長度必須是型別暫存器數的整數倍。

裝置前綴（D-049）：`名稱.hr[n]` 讀寫以 `connect … as 名稱` 宣告的裝置，所有修飾照常使用（`plc.hr[0..3]:f32`、`plc.hr[100].3`）。不加前綴的位址作用在預設裝置（沒有 `as` 的 `connect`）。

### 4.4 陳述句

| 陳述句 | 語意 |
|---|---|
| `connect tcp "host:port" [unit n] [timeout T] [as name]` | 建立 TCP 連線。預設 port 502、unit 1、timeout 1s |
| `connect rtu "COM3" [baud n] [parity N\|E\|O] [stopbits 1\|2] [unit n] [timeout T] [as name]` | 建立 RTU 連線。預設 9600、N、1 |
| `unit expr` | 切換預設裝置的 slave id（1–247） |

`as name`（D-049）：宣告一台有名稱的裝置（連線 + unit），之後用 `name.hr[0]` 存取；同一支 script 可以有多台。端點相同的裝置共用同一條連線，設定必須一致。有名稱的裝置不受 `unit` 陳述句影響。所有讀寫依序執行，不並行。
| `option key = value` | 見 4.7 |
| `reg = expr` | 寫入 |
| `let name = expr` | 宣告或重新指定變數 |
| `name = expr` | 指定已宣告的變數（D-058）；名稱還沒宣告是 MS1101 |
| `const NAME = expr` | 宣告全域常數（D-055），只能在檔案最上層。值必須是常數運算式（字面值、陣列、運算子、前面的常數）；整個檔案（含副程式、`finally`）都看得到，不能重新指定 |
| `wait expr [for T] [every T] [timeout T] [else fail "msg"]` | 輪詢到 expr 為真。預設 `every 100ms`；沒寫 timeout 就無限等待（仍可被 Stop）。有 `for` 時 expr 要在輪詢中**連續**成立 T 才算過，一次不成立就重新計時；timeout 是從 `wait` 開始的總時間（D-052） |
| `delay expr` | 等待指定時間，expr 必須是時間型別 |
| `expect expr [else fail "msg"]` | 不成立時 script 以失敗結束 |
| `fail ["msg"]` | 立即以失敗結束 |
| `log "..."` | 輸出訊息 |
| `if expr { } [else if ... ] [else { }]` | 分支 |
| `repeat expr [as i] { }` | 執行固定次數，`i` 從 0 開始 |
| `while expr [timeout T] { }` | 條件迴圈；超過 timeout 視為失敗 |
| `loop { }` | 明確的無窮迴圈，只能靠 `break`、`fail` 或 Stop 結束 |
| `break` | 跳出最內層迴圈 |
| `continue` | 結束這一次迭代，進入最內層迴圈的下一次（D-050） |
| `finally { }` | 只能出現一次，且必須在檔案最後。見 6.4 |
| `sub name(a, b) { }` | 定義副程式（D-051），只能在檔案最上層。本體只看得到參數與自己的變數；參數當成前綴使用（`a.hr[0]`）即為裝置參數 |
| `name(expr, ...)` | 呼叫副程式。呼叫只能單獨一行，或是 `let x = name(...)`、`x = name(...)` 的整個右邊 |
| `return [expr]` | 結束副程式回到呼叫端，可帶回一個值 |

### 4.5 運算式

優先順序由高到低：

| 優先 | 運算子 |
|---|---|
| 1 | `( )`、位址讀取、陣列 `[a, b]`、字面值、變數、`elapsed` |
| 2 | 一元 `-`、`~` |
| 3 | `*` `/` `%` |
| 4 | `+` `-` |
| 5 | `<<` `>>` |
| 6 | `&` |
| 7 | `\|` |
| 8 | `==` `!=` `<` `<=` `>` `>=` |
| 9 | `not` |
| 10 | `and` |
| 11 | `or` |

`not a == b` 解析為 `not (a == b)`。`and`、`or` 為短路求值。

`elapsed`（D-052）：從 script 開始經過的時間（Duration），單調時鐘、捨去到整數毫秒，暫停的時間也算；每次求值重新取時間。保留字。

**位址出現在運算式中即為讀取。** 同一個陳述句的一次求值中，相同的 `(裝置, unit, 空間, 起始位址, 長度, 型別)` 只讀一次（快取在該次求值內）。`wait` 每次輪詢都是新的一次求值。

### 4.6 字串插值

`"{expr}"` 內為完整運算式，由 AstBuilder 以 `expr` 規則二次解析，錯誤位置要換算回原始檔的行列。格式：整數為十進位，浮點數為最短可還原表示，布林為 `ON`/`OFF`，陣列為 `[1, 2, 3]`。MVP 不支援格式字串（如 `{x:X4}`），列為之後的擴充。

### 4.7 option

| key | 值 | 預設 | 說明 |
|---|---|---|---|
| `byteorder` | `ABCD` `CDAB` `BADC` `DCBA` | `ABCD` | 32/64 位元型別的 byte/word 順序 |
| `addressing` | `zero_based` `one_based` | `zero_based` | |
| `write_mode` | `auto` `fc16` | `auto` | `fc16` 時單一暫存器寫入也用 FC16 |
| `wait_every` | 時間 | `100ms` | `wait` 預設輪詢週期 |

`option` 立即生效，影響其後的陳述句。

---

## 5. 文法（ModScript.g4）

```antlr
grammar ModScript;

// ================= parser =================
script       : NL* (stmt (NL+ stmt)*)? NL* (finallyBlock NL*)? EOF ;
finallyBlock : 'finally' block ;
block        : '{' NL* (stmt NL+)* '}' ;

stmt         : connectStmt | unitStmt | optionStmt
             | writeStmt   | letStmt
             | waitStmt    | delayStmt | expectStmt | failStmt | logStmt
             | ifStmt      | repeatStmt | whileStmt | loopStmt | breakStmt
             | continueStmt                                   // D-050
             | constStmt                                      // D-055
             | subDecl     | callStmt   | returnStmt          // D-051
             | assignStmt                                     // D-058
             ;

connectStmt  : 'connect' transport=('tcp' | 'rtu') STRING connOpt* ('as' device=ID)? ;   // as：D-049
connOpt      : key=('unit' | 'timeout' | ID) literal ;      // ID: baud, parity, stopbits
unitStmt     : 'unit' expr ;
optionStmt   : 'option' ID '=' (ID | literal) ;

writeStmt    : regRef '=' expr ;
letStmt      : 'let' ID '=' expr ;
constStmt    : 'const' ID '=' expr ;                          // D-055
assignStmt   : ID '=' expr ;                                  // D-058

waitStmt     : 'wait' expr ('for' expr)? ('every' expr)? ('timeout' expr)? ('else' failStmt)? ;   // for：D-052
delayStmt    : 'delay' expr ;
expectStmt   : 'expect' expr ('else' failStmt)? ;
failStmt     : 'fail' STRING? ;
logStmt      : 'log' STRING ;

ifStmt       : 'if' expr block ('else' (ifStmt | block))? ;
repeatStmt   : 'repeat' expr ('as' ID)? block ;
whileStmt    : 'while' expr ('timeout' expr)? block ;
loopStmt     : 'loop' block ;
breakStmt    : 'break' ;
continueStmt : 'continue' ;

subDecl      : 'sub' name=ID '(' (ID (',' ID)*)? ')' block ;   // D-051
callStmt     : call ;
returnStmt   : 'return' expr? ;
call         : name=ID '(' (expr (',' expr)*)? ')' ;

regRef       : (device=ID '.')? space=('coil' | 'di' | 'hr' | 'ir')    // 裝置前綴：D-049
               '[' expr ('..' expr)? ']'
               ('.' INT)?
               (':' dtype)? ;
dtype        : 'u16' | 'i16' | 'u32' | 'i32' | 'f32' | 'f64' ;

expr         : '(' expr ')'                                          # Paren
             | regRef                                                # Read
             | '[' expr (',' expr)* ']'                              # Array
             | literal                                               # Lit
             | call                                                  # CallE     // 位置由 Analyzer 限制（MS1121）
             | 'elapsed'                                             # Elapsed   // D-052
             | ID                                                    # Var
             | op=('-' | '~') expr                                   # Unary
             | expr op=('*' | '/' | '%') expr                        # Mul
             | expr op=('+' | '-') expr                              # Add
             | expr op=('<<' | '>>') expr                            # Shift
             | expr op='&' expr                                      # BitAnd
             | expr op='|' expr                                      # BitOr
             | expr op=('==' | '!=' | '<' | '<=' | '>' | '>=') expr  # Cmp
             | 'not' expr                                            # Not
             | expr 'and' expr                                       # And
             | expr 'or' expr                                        # Or
             ;

literal      : INT | HEX | FLOAT | DURATION | STRING
             | 'ON' | 'OFF' | 'true' | 'false' ;

// ================= lexer =================
DURATION     : DIGITS ('ms' | 's' | 'm') ;
HEX          : '0x' [0-9a-fA-F]+ ;
FLOAT        : DIGITS '.' DIGITS ;
INT          : DIGITS ;
fragment DIGITS : [0-9]+ ;
STRING       : '"' (~["\\\r\n] | '\\' .)* '"' ;
ID           : [a-zA-Z_] [a-zA-Z_0-9]* ;
COMMENT      : ('//' | '#') ~[\r\n]* -> skip ;
NL           : '\r'? '\n' ;
WS           : [ \t]+ -> skip ;
```

備註：
- `0..3` 會切成 `INT '..' INT`，因為 `FLOAT` 要求小數點後有數字。需有測試覆蓋。
- ANTLR 左遞迴規則中越前面的分支優先順序越高；`Not` 刻意放在 `Cmp` 之後。需有測試覆蓋 `not a == b`。
- 語法錯誤必須轉成 `Diagnostic`（含行列），不可只輸出到 console。使用自訂 `IAntlrErrorListener`。

---

## 6. 語意

### 6.1 值型別

| 型別 | 來源 |
|---|---|
| `Int`（64-bit） | 整數字面值、u16/i16/u32/i32 讀取、bit 讀取（0/1） |
| `Float`（double） | 浮點字面值、f32/f64 讀取 |
| `Bool` | `ON`/`OFF`/`true`/`false`、比較結果、coil/di 讀取 |
| `Duration` | 時間字面值 |
| `String` | 字串字面值（只能用於 `log`、`fail`、`connect`） |
| `Array` | 範圍讀取、陣列字面值 |

轉換規則：
- `Int` 與 `Float` 混合運算結果為 `Float`。
- `Bool` 可隱式轉為 `Int`（1/0）用於寫入 coil 或 bit；條件判斷中 `Int` 非 0 為真。
- `Duration` 只能和 `Duration` 比較或加減，可乘除 `Int`/`Float`。`Duration / Duration` 得到 `Int`，捨去小數（`dt / 1ms` 是毫秒數；D-052）。
- 整數除以 0、溢位等執行期錯誤 → script 失敗，錯誤指向該行。

### 6.2 寫入規則

| 目標 | 允許的值 | 功能碼 |
|---|---|---|
| `coil[n]` | Bool / Int(0,1) | FC05 |
| `coil[a..b]` | 長度相符的 Array | FC15 |
| `hr[n]` / `hr[n]:u16` | 0–65535 | FC06（`write_mode=fc16` 時 FC16） |
| `hr[n]:i16` | -32768–32767，以二補數寫入 | 同上 |
| `hr[n]:u32/i32/f32` | 範圍內數值，依 byteorder 拆成 2 個暫存器 | FC16 |
| `hr[n]:f64` | 4 個暫存器 | FC16 |
| `hr[a..b]` | 長度相符的 Array | FC16 |
| `hr[n].k` | Bool / Int(0,1) | 先 FC03 讀，改 bit，再 FC06 寫（read-modify-write） |

超出範圍的值 → 執行期失敗，不做截斷。

### 6.3 錯誤處理

- Modbus exception response（如 02 Illegal Data Address）、逾時、斷線 → script 失敗，`Diagnostic` 包含行號、功能碼、exception code。
- MVP 不重試、不提供 `try/catch`。（`try` / `catch` / `retry` 已依 docs/decisions.md D-044 實作；仍不自動重試。）

### 6.4 結束與 finally

Script 的結束狀態：`Completed`、`Failed`、`Stopped`。

`finally` 在三種狀態下都會執行：
- 在執行 `finally` 前，取消原本的執行（含進行中的 `delay`/`wait`），再用**新的** CancellationToken 執行 `finally`。
- `finally` 有時間上限 5 秒（之後可設定），超時即中止並在結果中標記。
- `finally` 裡的錯誤不會覆蓋原本的結束狀態，但要另外回報。
- `finally` 內不可使用 `loop`、`while`、沒有 timeout 的 `wait`（靜態檢查）。

### 6.5 迴圈與無窮迴圈

- `repeat n`：n 在進入時求值一次，必須是非負整數。
- `while cond timeout T`：超過 T → 失敗。沒寫 timeout 也合法。
- `loop`：明確的無窮迴圈。
- `while true`（條件為常數真）：警告 `MS2001`，建議改用 `loop`。
- 迴圈內沒有任何「會阻塞的陳述句」（`delay`、`wait`、任何 Modbus 讀寫）→ 錯誤 `MS2002`。
- 執行期保護：每次迴圈迭代之間至少間隔 1ms。

---

## 7. 靜態檢查（Analyzer）

每個檢查都要有一個代碼與測試。

| 代碼 | 嚴重度 | 規則 |
|---|---|---|
| MS1001 | Error | 語法錯誤 |
| MS1101 | Error | 使用未宣告的變數，或用 `x = …` 指定未宣告的變數（D-058） |
| MS1102 | Error | 寫入唯讀空間（`di`、`ir`） |
| MS1103 | Error | 在 `coil`/`di` 上使用 `.bit` 或 `:type` |
| MS1104 | Error | bit 索引不在 0–15 |
| MS1105 | Error | 常數範圍 `a > b`，或長度超過協定上限（讀 coil/di 2000、讀暫存器 125、寫 coil 1968、寫暫存器 123） |
| MS1106 | Error | 範圍長度不是型別暫存器數的整數倍 |
| MS1107 | Error | `break`（或 `continue`，D-050）不在迴圈內 |
| MS1108 | Error | 在第一個 `connect` 之前執行 Modbus 讀寫（D-049 後依裝置判定） |
| MS1109 | Error | `delay`/`for`/`every`/`timeout` 的值不是 Duration（可在編譯期判定時） |
| MS1110 | Error | 未知的 `option` key 或值 |
| MS1111 | Error | `finally` 內使用 `loop`、`while` 或沒有 timeout 的 `wait` |
| MS1126 | Error | `wait … for T timeout U`，T 比 U 長（兩者都能在編譯期判定時；D-052） |
| MS1127 | Error | `const` 不在最上層、名稱衝突、值不是常數運算式或算不出來（D-055） |
| MS1128 | Error | `let`、`x = …` 或 `repeat … as` 指定常數（D-055） |
| MS2001 | Warning | `while` 條件為常數真，建議用 `loop` |
| MS2002 | Error | 迴圈內沒有會阻塞的陳述句 |
| MS2003 | Warning | 宣告了但沒使用的變數或常數 |

---

## 8. 執行期

### 8.1 Interpreter

- 走訪 AST 執行，不編譯成其他形式。
- 程式計數器概念：目前執行中的陳述句（含其所在的迴圈與迭代次數）。
- 全程 async；所有 Modbus 呼叫、`delay`、`wait` 都必須接受同一個 `CancellationToken`。
- 每個陳述句執行前呼叫 `ExecutionControl.BeforeStatementAsync(span, ct)`。

### 8.2 ExecutionControl

| 指令 | 行為 |
|---|---|
| Run | 連續執行，遇到斷點停下 |
| Step | 執行一個陳述句後停下（進入區塊或副程式時停在第一行，即 Step Into） |
| Step Over | 和 Step 相同，但呼叫副程式的那一行整個執行完才停（D-051） |
| Step Out | 執行到目前的副程式結束，停在呼叫端的下一個陳述句；在主程式裡等同 Run（D-051） |
| Pause | 目前陳述句完成後停下（不中斷進行中的 Modbus 交易） |
| Stop | 取消 token，跳到 `finally` |
| 斷點 | 以行號設定；執行到該行的陳述句**之前**停下 |

`delay` 與 `wait` 在 Pause 時：等待照常計時（MVP 簡化），但不會進入下一行。

### 8.3 事件

```csharp
public abstract record ExecEvent(DateTimeOffset Time);
public record ScriptStarted(DateTimeOffset Time) : ExecEvent(Time);
public record LineEntered(DateTimeOffset Time, SourceSpan Span, IReadOnlyList<int> LoopIterations,
    IReadOnlyList<CallFrame>? CallStack = null) : ExecEvent(Time);   // CallStack：D-051
public record LineExited(DateTimeOffset Time, SourceSpan Span, LineResult Result) : ExecEvent(Time); // Ok / Failed
public record LineWaiting(DateTimeOffset Time, SourceSpan Span, int PollCount, string LastValue,
    TimeSpan? Held = null, TimeSpan? HoldFor = null) : ExecEvent(Time);   // Held / HoldFor：wait … for（D-052）
public record FrameSent(DateTimeOffset Time, SourceSpan Span, byte[] Bytes) : ExecEvent(Time);
public record FrameReceived(DateTimeOffset Time, SourceSpan Span, byte[] Bytes, TimeSpan Elapsed) : ExecEvent(Time);
public record LogEmitted(DateTimeOffset Time, SourceSpan Span, string Message) : ExecEvent(Time);
public record Paused(DateTimeOffset Time, SourceSpan Span, PauseReason Reason,
    IReadOnlyList<CallFrame>? CallStack = null) : ExecEvent(Time);   // Step / Pause / Breakpoint；CallStack：D-051
public record ScriptFinished(DateTimeOffset Time, FinishStatus Status, Diagnostic? Error, FinallyResult? Finally) : ExecEvent(Time);
```

- 事件透過 `IObservable<ExecEvent>` 或 `Channel<ExecEvent>` 送出，訂閱端慢不可以拖慢執行（有界 channel，滿了就丟棄最舊的 `Frame*`/`LineWaiting` 事件，其他事件不可丟）。
- `IModbusTransport` 要能回報原始 TX/RX bytes（RTU 含 CRC，TCP 含 MBAP header），以填入 `FrameSent`/`FrameReceived`。

### 8.4 IModbusTransport

```csharp
public interface IModbusTransport : IAsyncDisposable
{
    Task ConnectAsync(ConnectOptions options, CancellationToken ct);
    Task<bool[]>   ReadCoilsAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<bool[]>   ReadDiscreteInputsAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<ushort[]> ReadHoldingRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<ushort[]> ReadInputRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task WriteSingleCoilAsync(byte unit, ushort addr, bool value, CancellationToken ct);
    Task WriteMultipleCoilsAsync(byte unit, ushort start, bool[] values, CancellationToken ct);
    Task WriteSingleRegisterAsync(byte unit, ushort addr, ushort value, CancellationToken ct);
    Task WriteMultipleRegistersAsync(byte unit, ushort start, ushort[] values, CancellationToken ct);
    event Action<FrameDirection, byte[]>? Frame;   // 原始封包
}
```

型別轉換（u32/i32/f32/f64 與 byteorder）放在 Runtime 層的獨立類別 `RegisterCodec`，不放在 transport 裡，並有完整單元測試（四種 byteorder × 各型別，含負數與 NaN）。

`FakeTransport`：記憶體內的四個位址空間，可預設值、可注入延遲與 exception code、記錄所有呼叫，用於 runtime 測試。

---

## 9. 里程碑

每個里程碑完成時：所有測試通過、`examples/` 內的範例都能跑過對應階段、更新 `docs/decisions.md`。

### M1：Parser 與 AST
- 完成 `ModScript.g4`、AstBuilder、語法錯誤 → Diagnostic。
- 每個 AST 節點帶 `SourceSpan(StartLine, StartCol, EndLine, EndCol)`。
- **完成條件**：4.1 的範例可解析；每種陳述句至少一個正向測試；`0..3`、`not a == b`、`} else {`、插值二次解析的錯誤位置有測試；常見錯誤（缺 `}`、未知關鍵字）產生正確行列的 Diagnostic。

### M2：Analyzer
- 實作第 7 節所有檢查。
- **完成條件**：每個代碼至少一個觸發測試、一個不觸發的測試。

### M3：Interpreter + FakeTransport
- 實作第 6、8 節（不含真實傳輸）。
- **完成條件**：
  - 讀寫各空間、各型別、各 byteorder 的結果正確（對 FakeTransport 驗證）。
  - 同一陳述句內相同位址只讀一次。
  - `wait` 成功 / timeout；`while timeout`；`break`；`repeat as i`。
  - Stop 在 `delay 1h` 中能在 100ms 內停止，且 `finally` 有執行。
  - `finally` 超時、`finally` 內錯誤的回報。
  - Step / Pause / 斷點的事件順序正確。
  - Modbus exception 產生指向正確行號的錯誤。

### M4：真實傳輸
- `NModbusTransport`（TCP、RTU），能回報原始封包。
- **完成條件**：對 in-process NModbus TCP slave 跑通 4.1 範例（`loop` 部分以 Stop 結束）；封包 bytes 與預期一致。RTU 至少有使用 loopback 或 mock serial 的測試。

### M5：CLI
```
modscript check script.mbs            # 只做 parse + analyze
modscript run script.mbs [--trace]    # 執行；--trace 顯示行號與封包
```
- `--trace` 輸出格式：
  ```
  [  0.012s] L3   hr[100] = 1234
              TX 00 01 00 00 00 06 01 06 00 64 04 D2
              RX 00 01 00 00 00 06 01 06 00 64 04 D2  (12 ms)
  ```
- Ctrl+C = Stop（會執行 `finally`）；再按一次強制結束。
- 結束代碼：0 Completed、1 Failed、2 Stopped、3 靜態檢查錯誤。

### M6：GUI（Avalonia UI，見 docs/decisions.md D-048）
- 程式碼編輯區：逐行高亮（執行中、等待、完成、失敗）、行號區點擊設定斷點、迴圈行顯示迭代次數；`#region` / `#endregion` 註解標出的區段可以摺疊（D-057）。
- 控制列：Run / Step / Pause / Stop；有副程式時另有 Step Into / Step Out（D-051）。
- 封包面板：依行號分組；`wait` 的輪詢封包收合成「×N，最後值」。
- 效能：高亮更新節流至約 30 Hz；封包與 log 用 ring buffer（預設各 10,000 筆）。

---

## 10. 之後的擴充（不在 MVP）

- `try { } catch { }`（已實作，見 docs/decisions.md D-044）、重試修飾詞
- 字串插值格式（`{x:X4}`）
- 相鄰位址讀取自動合併
- FC22（Mask Write Register）取代 bit 的 read-modify-write
- 多連線（已實作，見 docs/decisions.md D-049：`connect ... as plc1`、`plc1.hr[0]`）
- `foreach x in [..]`
- HSL Communication transport
- Language Server（VS Code 語法高亮、診斷、補全）
- 副程式（已實作，見 docs/decisions.md D-051：`sub`、`return`、裝置參數）；`include` / 多檔案仍未做
- 經過時間 `elapsed`、`wait … for`（已實作，見 docs/decisions.md D-052）；時間戳記 / 日期型別、Timer 物件不做
