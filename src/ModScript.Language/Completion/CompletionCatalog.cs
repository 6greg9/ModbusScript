using ModScript.Language.Ast;

namespace ModScript.Language.Completion;

/// <summary>候選的種類（GUI 以標籤區分）。</summary>
public enum CompletionKind { Keyword, Variable, AddressSpace, Type, ErrorKind, Option, Constant, Device, Subroutine }

/// <summary>一個候選：插入的文字、種類與說明。</summary>
public sealed record CompletionItem(string Text, CompletionKind Kind, string Description);

/// <summary>
/// 候選的說明文字（D-045）。內容與 skills/modscript/references 的 language.md、diagnostics.md 一致；
/// 改了語言要同步更新這裡（有測試檢查每個關鍵字、錯誤類別、option 都有說明）。
/// </summary>
public static class CompletionCatalog
{
    /// <summary>常數名稱的說明（D-055）。</summary>
    public const string ConstDescription = "常數";

    public static readonly IReadOnlyDictionary<string, string> Keywords = new Dictionary<string, string>
    {
        ["connect"] = "連線：connect tcp \"host:port\" 或 connect rtu \"COM3\"；加上 as 名稱可以同時連多台裝置",
        ["tcp"] = "Modbus TCP：\"host\" 或 \"host:port\"（預設 port 502）",
        ["rtu"] = "Modbus RTU（序列埠）：\"COM3\"；預設 9600、N、1",
        ["unit"] = "slave id（1–247）。陳述句 unit n 只切換預設裝置之後請求的 id，不重新連線",
        ["timeout"] = "時間上限，例如 timeout 5s",
        ["option"] = "設定：byteorder、addressing、write_mode、wait_every，從這一行起生效",
        ["let"] = "宣告變數；外層已有同名變數時是重新指定",
        ["const"] = "宣告常數：const 名稱 = 值，只能寫在檔案最上層；整個檔案（含副程式）都看得到，不能重新指定",
        ["wait"] = "輪詢直到條件成立：wait cond [for T] [every T] [timeout T] [else fail \"msg\"]；沒寫 timeout 會一直等",
        ["for"] = "wait 的條件要連續成立這麼久才算過，例如 wait ir[0] > 500 for 10s timeout 2m",
        ["every"] = "wait 的輪詢週期（預設 100ms，或 option wait_every）",
        ["else"] = "if 的其他分支；或 wait / expect 失敗時：else fail \"訊息\"",
        ["fail"] = "立即失敗（MS3001，fail 類別），可附訊息",
        ["delay"] = "等待一段時間，例如 delay 500ms",
        ["expect"] = "條件不成立就失敗（MS3002，check 類別）",
        ["log"] = "輸出訊息；只接受字串，值用插值 \"{hr[0]}\"",
        ["if"] = "條件分支：if cond { } else if cond { } else { }",
        ["repeat"] = "重複 n 次：repeat n [as i] { }，i 從 0 開始",
        ["as"] = "repeat 的索引變數名稱（從 0 開始），或 connect 的裝置名稱",
        ["while"] = "條件迴圈：while cond [timeout T] { }",
        ["loop"] = "無窮迴圈；用 break、fail 或停止結束",
        ["break"] = "跳出最內層迴圈",
        ["continue"] = "結束這一次迭代，進入最內層迴圈的下一次（while 會重新判斷條件）",
        ["try"] = "攔截區塊內的執行期錯誤：try { } catch 類別 { }",
        ["catch"] = "處理 try 內的錯誤；可列類別（comm、check…），不寫類別就攔截全部（必須放最後）",
        ["retry"] = "回到所屬 try 的開頭重新執行（只能在 catch 內）",
        ["sub"] = "定義副程式：sub 名稱(參數) { }，只能寫在檔案最上層；呼叫時寫 名稱(引數)",
        ["return"] = "結束副程式回到呼叫端；return 值 帶回一個值（let x = f(…)）",
        ["finally"] = "不論完成、失敗或停止都會執行，用來把裝置恢復安全狀態；只能有一個，放在檔案最後",
        ["not"] = "邏輯反相：not a == b 是 not (a == b)",
        ["and"] = "邏輯且（短路求值）",
        ["or"] = "邏輯或（短路求值）",
        ["coil"] = "線圈（可讀寫的 bit，FC01 / FC05 / FC15）",
        ["di"] = "離散輸入（唯讀 bit，FC02）",
        ["hr"] = "保持暫存器（可讀寫，FC03 / FC06 / FC16）",
        ["ir"] = "輸入暫存器（唯讀，FC04）",
        ["u16"] = "無號 16 位元（1 個暫存器，預設）",
        ["i16"] = "有號 16 位元（1 個暫存器）",
        ["u32"] = "無號 32 位元（2 個暫存器，依 byteorder）",
        ["i32"] = "有號 32 位元（2 個暫存器，依 byteorder）",
        ["f32"] = "32 位元浮點數（2 個暫存器，依 byteorder）",
        ["f64"] = "64 位元浮點數（4 個暫存器，依 byteorder）",
        ["ascii"] = "ASCII 字串（每個暫存器 2 個字元，範圍讀成一個字串；位元組順序依 ascii_order）",
        ["ON"] = "布林真（等同 true）",
        ["OFF"] = "布林假（等同 false）",
        ["true"] = "布林真（等同 ON）",
        ["false"] = "布林假（等同 OFF）",
        ["elapsed"] = "從 script 開始經過的時間（整數毫秒）；let t0 = elapsed … elapsed - t0，dt / 1ms 換成毫秒數",
    };

    public static readonly IReadOnlyDictionary<ErrorKind, string> ErrorKinds = new Dictionary<ErrorKind, string>
    {
        [ErrorKind.Fail] = "MS3001：執行到 fail",
        [ErrorKind.Check] = "MS3002–MS3004：expect 不成立、wait / while 逾時（含 else fail）",
        [ErrorKind.Modbus] = "MS3101：裝置回 exception response（通訊正常，但裝置拒絕）",
        [ErrorKind.Comm] = "MS3102–MS3104：沒回應、斷線、連不上、尚未連線",
        [ErrorKind.Script] = "MS3201–MS3206：script 本身的錯誤（型別、範圍、位址…）",
        [ErrorKind.Internal] = "MS3999：內部錯誤",
    };

    /// <summary>option key → 說明。</summary>
    public static readonly IReadOnlyDictionary<string, string> OptionKeys = new Dictionary<string, string>
    {
        ["byteorder"] = "32 / 64 位元值的位元組順序：ABCD、CDAB、BADC、DCBA",
        ["addressing"] = "位址從 0 或 1 起算：zero_based（預設）、one_based",
        ["write_mode"] = "寫入功能碼：auto（單一暫存器用 FC06）、fc16（一律 FC16）",
        ["wait_every"] = "wait 的預設輪詢週期，例如 option wait_every = 50ms",
        ["ascii_order"] = ":ascii 每個暫存器內的字元順序：AB（預設）、BA",
    };

    /// <summary>option key → 可用的值與說明（wait_every 的值是時間，沒有清單）。</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Value, string Description)>> OptionValues =
        new Dictionary<string, IReadOnlyList<(string, string)>>
        {
            ["byteorder"] =
            [
                ("ABCD", "big-endian，高字在前（預設）"),
                ("CDAB", "word swap，低字在前（很多 PLC）"),
                ("BADC", "byte swap，每個字內位元組交換"),
                ("DCBA", "little-endian"),
            ],
            ["addressing"] =
            [
                ("zero_based", "位址從 0 起算（協定位址，預設）"),
                ("one_based", "位址從 1 起算（hr[1] 是協定位址 0）"),
            ],
            ["write_mode"] =
            [
                ("auto", "單一暫存器用 FC06、單一 coil 用 FC05（預設）"),
                ("fc16", "暫存器一律用 FC16（裝置只支援 FC16 時）"),
            ],
            ["ascii_order"] =
            [
                ("AB", "高位元組是第一個字元：\"AB\" 存成 0x4142（預設）"),
                ("BA", "低位元組是第一個字元：\"AB\" 存成 0x4241"),
            ],
        };

    /// <summary>connect 選項 → 說明。</summary>
    public static readonly IReadOnlyDictionary<string, string> ConnectOptions = new Dictionary<string, string>
    {
        ["unit"] = "slave id（1–247，預設 1）",
        ["timeout"] = "連線與每次請求的逾時（預設 1s）",
        ["baud"] = "鮑率（預設 9600）",
        ["parity"] = "同位元：N、E、O（預設 N）",
        ["stopbits"] = "停止位元：1 或 2（預設 1）",
    };

    public static readonly IReadOnlyList<(string Value, string Description)> ParityValues =
    [
        ("N", "無同位元"),
        ("E", "偶同位元"),
        ("O", "奇同位元"),
    ];

    /// <summary>catch 區塊內的唯讀錯誤變數（與 Analyzer.ErrorVariables 相同）。</summary>
    public static readonly IReadOnlyDictionary<string, string> ErrorVariables = new Dictionary<string, string>
    {
        ["error_kind"] = "錯誤類別（字串），如 \"comm\"",
        ["error_code"] = "錯誤代碼（字串），如 \"MS3103\"",
        ["error_message"] = "錯誤訊息（字串）",
        ["error_line"] = "發生錯誤的行號（整數）",
        ["error_device"] = "發生錯誤的裝置名稱（字串）；預設裝置或與裝置無關的錯誤是 \"\"",
    };

    /// <summary>connect 後面的 as。</summary>
    public const string ConnectAs = "裝置名稱：connect … as plc，之後用 plc.hr[0] 存取（同時連多台裝置）";

    /// <summary>裝置名稱候選的說明。</summary>
    public const string DeviceDescription = "裝置（connect … as），後面接 .coil / .di / .hr / .ir";

    /// <summary>副程式名稱候選的說明。</summary>
    public const string SubDescription = "副程式（sub），呼叫時寫 名稱(引數)";

    internal static CompletionItem Keyword(string text, CompletionKind kind = CompletionKind.Keyword) =>
        new(text, kind, Keywords[text]);
}
