using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;

namespace ModScript.Language.Tests;

/// <summary>經過時間 `elapsed`、Duration ÷ Duration、`wait … for`（D-052）的語法、靜態檢查、格式化與自動完成。</summary>
public class TimeLanguageTests
{
    private const string C = "connect tcp \"h\"\n";

    private static IReadOnlyList<Diagnostic> Diags(string src) => ScriptCompiler.Compile(src).Diagnostics;

    private static Diagnostic Single(string code, string src) => Assert.Single(Diags(src), d => d.Code == code);

    private static void Clean(string src)
    {
        var d = Diags(src);
        Assert.True(d.Count == 0, string.Join("\n", d));
    }

    // ───────────── 語法 ─────────────

    [Fact]
    public void Parse_Elapsed()
    {
        var r = ScriptParser.Parse(C + "let t0 = elapsed\nlet dt = elapsed - t0\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var let = Assert.IsType<LetStmt>(r.Script!.Body[1]);
        var e = Assert.IsType<ElapsedExpr>(let.Value);
        Assert.Equal((2, 10, 2, 17), (e.Span.StartLine, e.Span.StartCol, e.Span.EndLine, e.Span.EndCol));
        var sub = Assert.IsType<BinaryExpr>(Assert.IsType<LetStmt>(r.Script.Body[2]).Value);
        Assert.IsType<ElapsedExpr>(sub.Left);
    }

    [Fact]
    public void Parse_WaitFor_AllClauses()
    {
        var r = ScriptParser.Parse(C + "wait hr[0] > 5 for 10s every 500ms timeout 2m else fail \"x\"\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var w = Assert.IsType<WaitStmt>(r.Script!.Body[1]);
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.IsType<DurationLiteral>(w.HoldFor).Value);
        Assert.Equal(TimeSpan.FromMilliseconds(500), Assert.IsType<DurationLiteral>(w.Every).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), Assert.IsType<DurationLiteral>(w.Timeout).Value);
        Assert.NotNull(w.ElseFail);
    }

    [Theory]
    [InlineData("wait hr[0] > 5 timeout 1s", false, true)]
    [InlineData("wait hr[0] > 5 for 1s", true, false)]
    [InlineData("wait hr[0] > 5 for 1s timeout 5s", true, true)]
    public void Parse_WaitFor_Optional(string src, bool hasFor, bool hasTimeout)
    {
        var w = Assert.IsType<WaitStmt>(ScriptParser.Parse(C + src).Script!.Body[1]);
        Assert.Equal((hasFor, hasTimeout), (w.HoldFor is not null, w.Timeout is not null));
    }

    [Theory]
    [InlineData("let elapsed = 1")]                              // 保留字
    [InlineData("let for = 1")]
    [InlineData("wait hr[0] > 5 every 1s for 2s")]               // 子句順序固定
    [InlineData("wait hr[0] > 5 timeout 5s for 2s")]
    [InlineData("elapsed = 1s")]
    public void Parse_Errors(string src) => Assert.True(ScriptParser.Parse(C + src).HasErrors);

    // ───────────── 型別與靜態檢查 ─────────────

    [Fact]
    public void Analyzer_ValidTimeScript_HasNoDiagnostics() => Clean(C + """
        let t0 = elapsed
        coil[0] = ON
        wait coil[0] == ON for 200ms every 50ms timeout 1s else fail "沒有穩定"
        let dt = elapsed - t0
        hr[200] = dt / 1ms
        expect dt < 2s else fail "太慢：{dt}"
        delay elapsed - t0
        """.Replace("\r\n", "\n") + "\n");

    [Fact]
    public void DurationDivision_IsInt_CanBeWrittenToRegister()
    {
        // Duration / Duration 是 Int：寫入暫存器、repeat 次數都可以
        Clean(C + "let n = 1s / 100ms\nrepeat n as i {\n    hr[i] = 2s / 1ms\n}\n");
        Assert.Equal(10L, ConstEval.Evaluate(Expr("1s / 100ms")));
        Assert.Equal(1L, ConstEval.Evaluate(Expr("1999ms / 1s")));     // 捨去小數
        Assert.Null(ConstEval.Evaluate(Expr("1s / 0ms")));            // 除以 0：留給執行期
    }

    private static Expr Expr(string text) =>
        Assert.IsType<LetStmt>(ScriptParser.Parse(C + "let x = " + text + "\n").Script!.Body[1]).Value;

    [Fact]
    public void Elapsed_IsDuration_ForDelayAndTimeout()
    {
        Clean(C + "delay elapsed\n");
        Single(DiagnosticCodes.NotDuration, C + "delay elapsed / 1ms\n");   // Int 不是時間
    }

    [Theory]
    [InlineData("wait hr[0] > 5 for 10 timeout 1m")]
    [InlineData("wait hr[0] > 5 for \"10s\" timeout 1m")]
    public void MS1109_ForIsNotDuration(string src)
    {
        var d = Single(DiagnosticCodes.NotDuration, C + src + "\n");
        Assert.Contains("for", d.Message);
    }

    [Theory]
    [InlineData("wait hr[0] > 5 for 10s timeout 5s", "for 10s 比 timeout 5s 長")]
    [InlineData("wait hr[0] > 5 for 2m timeout 90s", "for 2m 比 timeout 90s 長")]
    [InlineData("wait hr[0] > 5 for 1500ms timeout 1s", "for 1500ms 比 timeout 1s 長")]
    public void MS1126_HoldLongerThanTimeout(string src, string message)
    {
        var d = Single(DiagnosticCodes.HoldLongerThanTimeout, C + src + "\n");
        Assert.Contains(message, d.Message);
        Assert.Equal(2, d.Span.StartLine);
    }

    [Theory]
    [InlineData("wait hr[0] > 5 for 5s timeout 5s")]           // 相等：第一次就成立時可以剛好過
    [InlineData("wait hr[0] > 5 for 1s timeout 5s")]
    [InlineData("let t = 10s\nwait hr[0] > 5 for t timeout 5s\nlog \"{t}\"")]   // 不是常數：不檢查
    public void MS1126_NotReported(string src) =>
        Assert.DoesNotContain(Diags(C + src + "\n"), d => d.Code == DiagnosticCodes.HoldLongerThanTimeout);

    [Fact]
    public void MS1111_WaitForWithoutTimeout_InFinally() =>
        Single(DiagnosticCodes.InvalidInFinally, C + "log \"a\"\nfinally {\n    wait hr[0] == 1 for 1s\n}\n");

    [Fact]
    public void Elapsed_UsableInsideSub() =>
        Clean(C + "sub measure() {\n    let t0 = elapsed\n    delay 10ms\n    return elapsed - t0\n}\nlet dt = measure()\nlog \"{dt}\"\n");

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Format_ElapsedIsOperand_AndWaitFor()
    {
        var src = "connect tcp \"h\"\nlet dt = elapsed-1s\nlet n = -elapsed / 1ms\nwait hr[0]>5  for 10s   timeout 1m\n";
        var expected = "connect tcp \"h\"\nlet dt = elapsed - 1s\nlet n = -elapsed / 1ms\nwait hr[0] > 5 for 10s timeout 1m\n";
        Assert.Equal(expected, ScriptFormatter.Format(src).Text);
    }

    // ───────────── 自動完成 ─────────────

    private static List<string> Texts(string src)
    {
        int i = src.IndexOf('▌');
        return ScriptCompletion.Complete(src.Remove(i, 1), i)?.Items.Select(x => x.Text).ToList() ?? [];
    }

    [Fact]
    public void Completion_ElapsedInExpressions()
    {
        Assert.Contains("elapsed", Texts(C + "let t0 = ▌"));
        Assert.Contains("elapsed", Texts(C + "delay ▌"));
        Assert.Equal(["and", "or"], Texts(C + "if elapsed ▌"));                 // elapsed 後面接運算子
    }

    [Fact]
    public void Completion_WaitFor()
    {
        Assert.Equal(["for", "every", "timeout", "else", "and", "or"], Texts(C + "wait hr[0] == 1 ▌"));
        Assert.Equal(["every", "timeout", "else"], Texts(C + "wait hr[0] == 1 for 5s ▌"));
        Assert.Contains("elapsed", Texts(C + "wait hr[0] == 1 for ▌"));
        Assert.True(CompletionCatalog.Keywords.ContainsKey("for"));
        Assert.True(CompletionCatalog.Keywords.ContainsKey("elapsed"));
    }
}
