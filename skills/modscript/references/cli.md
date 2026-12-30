# modscript CLI

## 取得執行檔

在專案根目錄（需要 .NET SDK 10 以上與 Java；Java 用於 build 時以 ANTLR 產生 parser）：

```powershell
dotnet build src/ModScript.Cli -c Release
```

之後用：

| 平台 | 指令 |
|---|---|
| Windows | `src/ModScript.Cli/bin/Release/net10.0/modscript.exe` |
| 任何平台 | `dotnet src/ModScript.Cli/bin/Release/net10.0/modscript.dll` |
| 不先 build | `dotnet run --project src/ModScript.Cli -- <參數>`（每次都會檢查 build，較慢） |

以下用 `modscript` 代表上面任一種。

## 命令

```text
modscript check <script.mbs> [--json]
modscript run   <script.mbs> [--trace] [--sim [--set 位址=值]...] [--log | --log=路徑] [--log-trace]
modscript fmt   <script.mbs>... [--write | --check]
```

| 選項 | 說明 |
|---|---|
| `check` | 只做 parse + 靜態檢查，不連線 |
| `--json` | （check）診斷以 JSON 輸出到 stdout，stderr 不輸出 |
| `run` | 先檢查，有 Error 就不執行（結束代碼 3） |
| `--trace` | 印出每一行與 TX/RX 封包 |
| `--sim` | 使用記憶體內的模擬裝置，**不連線到真實設備**；所有位址初始為 0 / OFF，寫入會保留。每個（端點, unit）各有一份記憶體 |
| `--set` | （搭配 `--sim`）設定初始值，可重複：`--set hr[10]=1234`、`--set hr[11]=-2`、`--set hr[12]=0x00FF`、`--set di[5]=ON`、`--set coil[0]=1`；多台裝置加上名稱：`--set plc.hr[0]=5`（沒有名稱是預設裝置） |
| `--log` | （run）把 log、開始 / 結束、被攔截的錯誤、失敗原因寫進執行檔目錄下 `logs\` 的檔案（每次執行一個檔，10 MB 或跨日換新檔，保留 30 天）；stderr 會顯示檔案路徑 |
| `--log=路徑` | 指定 log 位置：以 `.log` 結尾為檔案（附加在後面），否則為資料夾。必須用 `=` 連接 |
| `--log-trace` | log 檔另外寫 TX/RX、wait 輪詢與 retry（隱含 `--log`） |
| `fmt` | 格式化；預設把結果印到 stdout（只能一個檔），不改檔案 |
| `--write` | （fmt）直接改寫檔案，只有內容有變的才寫 |
| `--check` | （fmt）只檢查；有檔案需要格式化時結束代碼 1，並在 stderr 列出檔名 |

`--set` 的位址是 **0-based 協定位址**（不受 script 裡的 `option addressing` 影響），每次設定一個 16 位元暫存器或一個 bit。f32 這類多暫存器的值要自己拆成兩個暫存器。初始值在那台裝置第一次 `connect` 時放進去；script 沒有連到的裝置，結束時會在 stderr 提醒「--set 沒有套用」。

## 結束代碼

| 代碼 | 意義 |
|---|---|
| 0 | Completed（check：沒有 Error，可能有 Warning） |
| 1 | Failed（執行期錯誤、`fail`、`expect` 不成立、逾時、Modbus 錯誤） |
| 2 | Stopped（Ctrl+C） |
| 3 | 靜態檢查有 Error |
| 4 | 參數錯誤、檔案讀不到，或 `--log` 的位置無法寫入 |

`fmt` 的結束代碼：0 成功（`--check`：全部已格式化）、1 有檔案需要格式化（只在 `--check`）、3 有語法錯誤（該檔不會被改）、4 參數或檔案錯誤。

## check --json 格式

```json
{
  "file": "test.mbs",
  "ok": false,
  "errors": 1,
  "warnings": 1,
  "diagnostics": [
    { "severity": "error", "code": "MS1109", "message": "delay 必須是時間（例如 500ms、5s），這裡是 整數",
      "line": 2, "column": 7, "endLine": 2, "endColumn": 8 },
    { "severity": "warning", "code": "MS2003", "message": "變數 'unused' 宣告了但沒有使用",
      "line": 3, "column": 5, "endLine": 3, "endColumn": 11 }
  ]
}
```

行、欄都是 1-based；`endColumn` 為結束字元的下一欄。`severity` 為 `error` 或 `warning`。

## 一般輸出

- stdout：`log` 訊息（每行一則）；加 `--trace` 時是 trace。
- stderr：診斷（附原始碼行與 `^` 標記）、結束摘要（`完成` / `失敗：...` / `已停止`）、finally 的錯誤。

```text
test.mbs(2,1): error MS3002: 門沒關
    expect di[5] == ON else fail "門沒關"
    ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^
```

## trace 格式

```text
[  0.012s] L3   hr[100] = 1234
            TX 00 01 00 00 00 06 01 06 00 64 04 D2
            RX 00 01 00 00 00 06 01 06 00 64 04 D2  (12 ms)
            WAIT #3 0
            LOG speed = 3000
```

- `[時間] L行號 原始碼`（去掉行尾註解）；`while` 條件或 `else if` 重新求值時會再印一次該行。
- TX / RX 是完整 ADU：TCP 含 7 位元組 MBAP（transaction id、protocol、length、unit），RTU 含 unit 與 CRC。RX 的功能碼最高位元為 1（例如 `83 02`）表示 exception response。
- `WAIT #n 值`：`wait` 第 n 次輪詢，值為比較式左邊（或整個條件）的值。
- 模擬裝置（`--sim`）的封包一律是 TCP 格式。
- 有名稱的裝置（`connect … as plc`）在 TX / RX 後面加上 `[plc]`：`TX [plc] 00 01 …`。預設裝置不加。

## 格式規則（fmt）

- 依區塊深度縮排 4 格；`}` 開頭的行少一層。
- 二元運算子與 `=` 兩側一個空格，`,` 後一個空格；`hr[0..3]:f32`、`hr[0].3`、`( )`、`[ ]` 內側不留空格；一元 `-` `~` 與運算元相連。
- 註解原樣保留；行尾註解盡量維持原本的欄位（放不下時與程式碼間隔 2 格）。
- 去掉行尾空白；連續空行壓成一行；區塊開頭 / 結尾與檔案開頭的空行移除；以一個換行結束；保留原本的換行字元（CRLF / LF）與 BOM。
- 字串內容（含插值）不變動。格式化不會改變語意（有測試比對格式化前後的 AST）。
- 有語法錯誤時不格式化。

## 建議的驗證流程

```powershell
modscript fmt script.mbs --write
modscript check script.mbs --json
modscript run script.mbs --sim --trace --set di[0]=ON
```

`--sim` 只驗證語法、流程與送出的封包；裝置不會自己改變狀態，所以等待裝置回應的 `wait` 會逾時，需要用 `--set` 預先給好值，或接受該行逾時失敗。
