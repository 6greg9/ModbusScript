using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;

namespace ModScript.Language.Tests;

/// <summary>多台裝置（D-049）與 continue（D-050）的語法、靜態檢查、格式化與自動完成。</summary>
public class MultiDeviceLanguageTests
{
    private const string Two = "connect tcp \"10.0.0.1\" as plc\nconnect rtu \"COM3\" baud 19200 unit 3 as meter\n";

    private static IReadOnlyList<Diagnostic> Diags(string src) => ScriptCompiler.Compile(src).Diagnostics;

    private static Diagnostic Single(string code, string src) => Assert.Single(Diags(src), d => d.Code == code);

    private static void None(string code, string src) => Assert.DoesNotContain(Diags(src), d => d.Code == code);

    // ───────────── 語法 ─────────────

    [Fact]
    public void Parse_ConnectAs_And_DevicePrefix()
    {
        var r = ScriptParser.Parse(Two + "plc.hr[0..3]:f32 = meter.ir[10].3\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var c = Assert.IsType<ConnectStmt>(r.Script!.Body[1]);
        Assert.Equal(("meter", 2, 41), (c.Device, c.DeviceSpan!.Value.StartLine, c.DeviceSpan.Value.StartCol));
        Assert.Equal(2, c.Options.Count);

        var w = Assert.IsType<WriteStmt>(r.Script.Body[2]);
        Assert.Equal(("plc", AddressSpace.HoldingRegister, DataType.F32, true), (w.Target.Device, w.Target.Space, w.Target.Type, w.Target.IsRange));
        var read = Assert.IsType<RegRef>(w.Value);
        Assert.Equal(("meter", AddressSpace.InputRegister, 3), (read.Device, read.Space, read.Bit));
        Assert.Equal((3, 20), (read.Span.StartLine, read.Span.StartCol));   // span 含裝置前綴
    }

    [Fact]
    public void Parse_WithoutAs_IsDefaultDevice()
    {
        var r = ScriptParser.Parse("connect tcp \"h\" unit 2\nhr[0] = 1\n");
        Assert.Null(Assert.IsType<ConnectStmt>(r.Script!.Body[0]).Device);
        Assert.Null(Assert.IsType<WriteStmt>(r.Script.Body[1]).Target.Device);
    }

    [Theory]
    [InlineData("let as = 1")]                       // as 本來就是關鍵字
    [InlineData("connect tcp \"h\" as")]             // 缺名稱
    [InlineData("connect tcp \"h\" as plc unit 1")]  // as 必須在最後
    [InlineData("let continue = 1")]                 // continue 成為保留字
    public void Parse_Errors(string src) => Assert.True(ScriptParser.Parse(src).HasErrors);

    [Fact]
    public void UnknownWordAtLineStart_StillReportsUnknownStatement()
    {
        // 行首的 ID 可能是裝置前綴，錯誤仍要指向那個字（D-005）
        var d = ScriptParser.Parse("connect tcp \"h\"\nwiat hr[0] == 1\n").Diagnostics;
        Assert.Equal((2, 1), (d[0].Span.StartLine, d[0].Span.StartCol));
        Assert.Contains("未知的陳述句或關鍵字 'wiat'", d[0].Message);
    }

    [Fact]
    public void Parse_Continue()
    {
        var r = ScriptParser.Parse("loop {\n    continue\n}\n");
        var loop = Assert.IsType<LoopStmt>(r.Script!.Body[0]);
        Assert.IsType<ContinueStmt>(Assert.Single(loop.Body.Statements));
    }

    // ───────────── 靜態檢查 ─────────────

    [Fact]
    public void TwoDevices_NoDiagnostics() =>
        Assert.Empty(Diags(Two + "plc.hr[0] = meter.ir[0]\nwait plc.di[0] == ON timeout 1s\nfinally {\n    plc.coil[0] = OFF\n}\n"));

    [Fact]
    public void DefaultAndNamed_CanBeMixed() =>
        Assert.Empty(Diags("connect tcp \"h\"\nconnect tcp \"m\" as meter\nhr[0] = meter.hr[0]\nunit 2\nhr[1] = 1\n"));

    [Fact]
    public void MS1117_UndefinedDevice()
    {
        var d = Single("MS1117", Two + "plcc.hr[0] = 1");
        Assert.Contains("未定義的裝置 'plcc'", d.Message);
        Assert.Equal((3, 1, 5), (d.Span.StartLine, d.Span.StartCol, d.Span.EndCol));
    }

    [Fact]
    public void MS1117_DeviceAndVariableShareNamespace()
    {
        Assert.Contains("和變數同名", Single("MS1117", "let plc = 1\nconnect tcp \"h\" as plc\nlog \"{plc}\"").Message);
        Assert.Contains("'x' 是變數", Single("MS1117", Two + "let x = 1\nlog \"{x}\"\nx.hr[0] = 1").Message);
        Assert.Contains("錯誤變數", Single("MS1117", "connect tcp \"h\" as error_device").Message);
        // repeat 的索引變數也算
        Single("MS1117", "connect tcp \"h\" as i\nrepeat 3 as i {\n    i.hr[0] = 1\n}");
    }

    [Fact]
    public void MS1118_NoDefaultDevice()
    {
        var d = Single("MS1118", Two + "hr[0] = 1");
        Assert.Contains("meter.hr[...]", d.Message);   // 建議第一個（依字母順序）裝置名稱
        Single("MS1118", Two + "unit 2");
        None("MS1118", "unit 2");                       // 完全沒有 connect：維持原本（不檢查）
        None("MS1118", "connect tcp \"h\"\nconnect tcp \"m\" as m\nunit 2\nhr[0] = 1");
    }

    [Fact]
    public void MS1108_PerDevice_InSourceOrder()
    {
        var d = Single("MS1108", "connect tcp \"h\"\nmeter.hr[0] = 1\nconnect tcp \"m\" as meter\n");
        Assert.Contains("connect … as meter 之前", d.Message);
        // try 內的 connect 也算（依原始碼順序），finally 可以用
        None("MS1108", "try {\n    connect tcp \"m\" as meter\n} catch comm {\n    delay 1s\n    retry\n}\nfinally {\n    meter.coil[0] = OFF\n}");
    }

    [Fact]
    public void MS1108_DefaultReadBeforeDefaultConnect()
    {
        // 有名稱的 connect 不算預設裝置的 connect
        var d = Single("MS1108", "connect tcp \"m\" as meter\nhr[0] = 1\nconnect tcp \"h\"");
        Assert.Equal(2, d.Span.StartLine);
    }

    [Theory]
    [InlineData("connect rtu \"COM3\" baud 9600 as a\nconnect rtu \"com3\" baud 19200 as b", true)]
    [InlineData("connect rtu \"COM3\" baud 9600 unit 1 as a\nconnect rtu \"COM3\" unit 2 as b", false)]             // 9600 是預設
    [InlineData("connect rtu \"COM3\" parity E as a\nconnect rtu \"COM3\" as b", true)]
    [InlineData("connect tcp \"H:502\" timeout 1s as a\nconnect tcp \"h\" timeout 2s as b", true)]                // 主機不分大小寫、預設 port
    [InlineData("connect tcp \"h:502\" timeout 1s as a\nconnect tcp \"h:503\" timeout 2s as b", false)]            // 端點不同
    [InlineData("connect tcp \"h\" timeout 1s\nconnect tcp \"h\" timeout 2s", false)]                               // 同一個裝置重新 connect
    [InlineData("connect tcp \"h\" timeout 1s\nconnect tcp \"h\" timeout 2s as b", true)]                            // 預設裝置與有名稱的
    [InlineData("let n = 3\nlog \"{n}\"\nconnect rtu \"COM{n}\" baud 9600 as a\nconnect rtu \"COM3\" baud 19200 as b", false)] // 插值：執行期才檢查
    public void MS1119_SharedLinkSettings(string src, bool expected)
    {
        var hit = Diags(src).Where(d => d.Code == "MS1119").ToList();
        Assert.Equal(expected ? 1 : 0, hit.Count);
        if (expected) Assert.Contains("只有 unit 可以不同", hit[0].Message);
    }

    [Fact]
    public void MS1114_ErrorDevice_IsReadOnly_And_Available() =>
        Assert.Empty(Diags(Two + "try {\n    plc.hr[0] = 1\n} catch comm {\n    log \"{error_device}\"\n}"))
        ;

    [Fact]
    public void MS1114_AssignErrorDevice() =>
        Single("MS1114", Two + "try {\n    plc.hr[0] = 1\n} catch comm {\n    let error_device = \"x\"\n}");

    [Theory]
    [InlineData("continue", true)]
    [InlineData("if true {\n    continue\n}", true)]
    [InlineData("loop {\n    delay 1s\n    continue\n}", false)]
    [InlineData("repeat 3 {\n    if true {\n        delay 1ms\n        continue\n    }\n}", false)]
    [InlineData("while hr[0] == 0 {\n    try {\n        continue\n    } catch {\n        continue\n    }\n}", false)]
    [InlineData("log \"a\"\nfinally {\n    repeat 2 {\n        coil[0] = OFF\n        continue\n    }\n}", false)]
    public void MS1107_ContinueOutsideLoop(string body, bool expected)
    {
        var hit = Diags("connect tcp \"h\"\n" + body).Where(d => d.Code == "MS1107").ToList();
        Assert.Equal(expected ? 1 : 0, hit.Count);
        if (expected) Assert.Contains("continue", hit[0].Message);
    }

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Formatter_DevicePrefix_And_As()
    {
        var r = ScriptFormatter.Format("connect tcp \"h\"    as   plc\nplc . hr [ 0 ] :f32 =  plc.ir[1 .. 2]\nloop {\ncontinue\n}\n");
        Assert.Equal("connect tcp \"h\" as plc\nplc.hr[0]:f32 = plc.ir[1..2]\nloop {\n    continue\n}\n", r.Text);
    }

    // ───────────── 自動完成 ─────────────

    private static CompletionResult? At(string src)
    {
        var offset = src.IndexOf('▌');
        return ScriptCompletion.Complete(src.Remove(offset, 1), offset);
    }

    private static List<string> Texts(string src) => At(src)?.Items.Select(i => i.Text).ToList() ?? [];

    [Fact]
    public void Completion_DevicesInExpression_And_StatementStart()
    {
        var expr = At(Two + "let a = ▌")!;
        Assert.Contains(expr.Items, i => i is { Text: "plc", Kind: CompletionKind.Device });
        Assert.Contains("meter", expr.Items.Select(i => i.Text));
        Assert.Contains("plc", Texts(Two + "▌"));
        // 宣告在後面的裝置也列出（整個檔案共用）
        Assert.Contains("late", Texts("connect tcp \"h\"\nlet a = ▌\nconnect tcp \"x\" as late"));
        // 游標所在的 connect 行打到一半的名稱不算
        Assert.DoesNotContain("pl", Texts("connect tcp \"h\" as pl\nlet a = 1\nlet b = ▌".Replace("as pl\n", "as pl▌\n").Replace("let b = ▌", "let b = 1")));
    }

    [Theory]
    [InlineData("plc.▌", new[] { "coil", "hr" })]                       // 行首：可寫入的空間
    [InlineData("let a = plc.▌", new[] { "coil", "di", "hr", "ir" })]
    [InlineData("log \"{meter.▌", new[] { "coil", "di", "hr", "ir" })]   // 插值內
    [InlineData("wait plc.di[0] == meter.▌", new[] { "coil", "di", "hr", "ir" })]
    public void Completion_AfterDeviceDot(string line, string[] expected)
    {
        var r = At(Two + line)!;
        Assert.Equal(expected, r.Items.Select(i => i.Text));
        Assert.True(r.TriggerOnEmptyPrefix);   // 打 . 就自動跳出
    }

    [Theory]
    [InlineData("nope.▌")]               // 不是裝置
    [InlineData("let a = hr[0].▌")]      // bit 索引
    [InlineData("let a = hr[0..▌")]      // 範圍
    public void Completion_OtherDots_NotOffered(string line) => Assert.Null(At(Two + line));

    [Fact]
    public void Completion_WriteWithDevicePrefix_OffersExpression()
    {
        Assert.Contains("meter", Texts(Two + "plc.hr[0] = ▌"));
        Assert.Equal(new[] { "u16", "i16", "u32", "i32", "f32", "f64", "ascii" }, Texts(Two + "plc.hr[0]:▌"));
        Assert.Empty(Texts(Two + "plc.coil[0]:▌"));
    }

    [Fact]
    public void Completion_ConnectAs()
    {
        Assert.Contains("as", Texts("connect tcp \"h\" unit 2 ▌"));
        Assert.Empty(Texts("connect tcp \"h\" as ▌"));
        Assert.Empty(Texts("connect tcp \"h\" as plc ▌"));
    }

    [Fact]
    public void Completion_Continue_OnlyInLoop()
    {
        Assert.Contains("continue", Texts("connect tcp \"h\"\nloop {\n    ▌"));
        Assert.Contains("continue", Texts("connect tcp \"h\"\nrepeat 3 {\n    try {\n        ▌"));
        Assert.DoesNotContain("continue", Texts("connect tcp \"h\"\n▌"));
    }

    [Fact]
    public void Completion_ErrorDevice_InCatch() =>
        Assert.Contains("error_device", Texts(Two + "try {\n    plc.hr[0] = 1\n} catch {\n    log \"{err▌"));
}
