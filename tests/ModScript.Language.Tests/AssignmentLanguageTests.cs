using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;

namespace ModScript.Language.Tests;

/// <summary>指定陳述句 <c>x = …</c>（D-058）的語法、靜態檢查、格式化與自動完成。</summary>
public class AssignmentLanguageTests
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
    public void Parse_Assignment_IsLetStmtMarkedAsAssignment()
    {
        var r = ScriptParser.Parse("let i = 0\ni = i + 1\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var let = Assert.IsType<LetStmt>(r.Script!.Body[0]);
        var assign = Assert.IsType<LetStmt>(r.Script.Body[1]);
        Assert.False(let.IsAssignment);
        Assert.True(assign.IsAssignment);
        Assert.Equal("i", assign.Name);
        Assert.Equal(new SourceSpan(2, 1, 2, 2), assign.NameSpan);
        Assert.IsType<BinaryExpr>(assign.Value);
    }

    [Fact]
    public void Parse_DevicePrefixWrite_AndCall_StillWork()
    {
        var r = ScriptParser.Parse("connect tcp \"h\" as plc\nsub f() {\n    plc.hr[0] = 1\n}\nf()\nplc.hr[1] = 2\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.IsType<WriteStmt>(r.Script!.Body[^1]);
        Assert.IsType<CallStmt>(r.Script.Body[^2]);
    }

    [Theory]
    [InlineData("let n = 0\nn += 2\n", "沒有「n += …」的寫法；請寫成 n = n + …")]
    [InlineData("let n = 1\nn *= 3\n", "沒有「n *= …」的寫法；請寫成 n = n * …")]
    public void CompoundAssignment_IsSyntaxError_WithHint(string src, string message)
    {
        var d = Assert.Single(ScriptParser.Parse(src).Diagnostics);
        Assert.Equal(DiagnosticCodes.SyntaxError, d.Code);
        Assert.Equal((2, 1), (d.Span.StartLine, d.Span.StartCol));
        Assert.Equal(message, d.Message);
    }

    // ───────────── 靜態檢查 ─────────────

    [Fact]
    public void Assign_DeclaredVariable_InLoop_IsClean() =>
        Clean(C + "let i = 0\nloop {\n    i = i + 1\n    log \"count: {i}\"\n    delay 1000ms\n}\n");

    [Fact]
    public void Assign_RepeatIndex_SubParameter_AndCallResult_AreClean() =>
        Clean(C + "sub twice(x) {\n    x = x * 2\n    return x\n}\nlet total = 0\nrepeat 3 as k {\n    k = k + 1\n    total = twice(k)\n    delay 1ms\n}\nlog \"{total}\"\n");

    [Fact]
    public void Assign_Undeclared_IsMS1101_WithLetHint()
    {
        var d = Single(DiagnosticCodes.UndeclaredVariable, C + "lgo = 1\n");
        Assert.Equal("變數 'lgo' 尚未宣告；第一次指定請用 let lgo = …", d.Message);
        Assert.Equal(new SourceSpan(2, 1, 2, 4), d.Span);
    }

    [Fact]
    public void Assign_BlockVariableOutsideBlock_ExplainsScope()
    {
        var d = Single(DiagnosticCodes.UndeclaredVariable, C + "if true {\n    let found = 1\n    log \"{found}\"\n}\nfound = 2\n");
        Assert.Contains("區塊內 let 的變數離開區塊就不見了", d.Message);
    }

    [Fact]
    public void Assign_MainVariableInSub_IsMS1101()
    {
        var d = Single(DiagnosticCodes.UndeclaredVariable, C + "let n = 0\nsub f() {\n    n = 1\n}\nf()\nlog \"{n}\"\n");
        Assert.Contains("副程式看不到主程式的變數", d.Message);
    }

    [Fact]
    public void Assign_BeforeLet_IsMS1101() =>
        Single(DiagnosticCodes.UndeclaredVariable, C + "x = 1\nlet x = 2\nlog \"{x}\"\n");

    [Fact]
    public void Assign_Const_IsMS1128()
    {
        var d = Single(DiagnosticCodes.AssignToConst, "const MAX = 3\n" + C + "MAX = 4\n");
        Assert.Equal("'MAX' 是常數（第 1 行），不能重新指定；要會變的值請換一個變數名稱", d.Message);
    }

    [Fact]
    public void Assign_ErrorVariable_IsMS1114() =>
        Single(DiagnosticCodes.AssignToErrorVariable, C + "try {\n    hr[0] = 1\n} catch comm {\n    error_code = 1\n}\n");

    [Fact]
    public void Assign_DeviceParameter_IsMS1122() =>
        Single(DiagnosticCodes.InvalidDeviceParam, "connect tcp \"h\" as plc\nsub f(dev) {\n    dev.hr[0] = 1\n    dev = 2\n}\nf(plc)\n");

    [Fact]
    public void Assign_SubWithoutReturnValue_IsMS1123() =>
        Single(DiagnosticCodes.InvalidReturn, C + "sub f() {\n    hr[0] = 1\n}\nlet x = 0\nx = f()\nlog \"{x}\"\n");

    [Fact]
    public void Assign_CallInsideExpression_IsMS1121() =>
        Single(DiagnosticCodes.CallNotAllowedHere, C + "sub f() {\n    return 1\n}\nlet x = 0\nx = f() + 1\nlog \"{x}\"\n");

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Format_Assignment() =>
        Assert.Equal("let i = 0\nloop {\n    i = i + 1\n    delay 1s\n}\n",
            ScriptFormatter.Format("let i = 0\nloop {\n     i=i+1\n    delay 1s\n}\n").Text);

    // ───────────── 自動完成 ─────────────

    private static List<CompletionItem> Items(string src)
    {
        int i = src.IndexOf('▌');
        return ScriptCompletion.Complete(src.Remove(i, 1), i)?.Items.ToList() ?? [];
    }

    [Fact]
    public void Completion_StatementStart_ListsVisibleVariables()
    {
        var items = Items(C + "let count = 0\nloop {\n    let inner = 1\n    ▌\n}\n");
        Assert.Contains(items, x => x.Text == "count" && x.Kind == CompletionKind.Variable);
        Assert.Contains(items, x => x.Text == "inner" && x.Kind == CompletionKind.Variable);
        Assert.DoesNotContain(Items(C + "loop {\n    let inner = 1\n    delay 1s\n}\n▌"), x => x.Text == "inner");
    }

    [Fact]
    public void Completion_AfterAssignEquals_SameAsLet()
    {
        var src = "sub f() {\n    return 1\n}\n" + C + "let count = 0\n";
        var assign = Items(src + "count = ▌").Select(x => x.Text).ToList();
        var let = Items(src + "let other = ▌").Select(x => x.Text).ToList();
        Assert.Contains("count", assign);
        Assert.Contains("f", assign);
        Assert.Equal(let.Order(), assign.Order());
    }
}
