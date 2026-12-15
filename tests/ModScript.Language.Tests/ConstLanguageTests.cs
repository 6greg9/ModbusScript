using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;

namespace ModScript.Language.Tests;

/// <summary>全域常數 `const`（D-055）的語法、靜態檢查、格式化與自動完成。</summary>
public class ConstLanguageTests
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
    public void Parse_ConstDecl()
    {
        var r = ScriptParser.Parse("const BASE = 100 + 2\n" + C);
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var c = Assert.IsType<ConstDecl>(r.Script!.Body[0]);
        Assert.Equal("BASE", c.Name);
        Assert.Equal((1, 7, 1, 11), (c.NameSpan.StartLine, c.NameSpan.StartCol, c.NameSpan.EndLine, c.NameSpan.EndCol));
        Assert.IsType<BinaryExpr>(c.Value);
    }

    [Fact]
    public void ConstIsKeyword_NotVariableName() =>
        Assert.Contains(Diags(C + "let const = 1\n"), d => d.Code == DiagnosticCodes.SyntaxError);

    // ───────────── 可以用的寫法 ─────────────

    [Fact]
    public void AllValueKinds_AndUse_AreClean() => Clean("""
        const N = 3
        const F = 1.5
        const B = true
        const T = 200ms
        const S = "OK"
        const A = [1, 2, N]
        const DERIVED = N * 2 + 1
        connect tcp "h"
        hr[DERIVED] = N
        delay T
        if B {
            log "{F} {S} {A}"
        }
        """);

    [Fact]
    public void VisibleInSubAndFinally_AndAnywhereInFile() => Clean("""
        connect tcp "h"
        sub write(v) {
            hr[BASE] = v
        }
        write(LATE)
        const BASE = 10
        const LATE = BASE + 1
        finally {
            hr[BASE] = 0
        }
        """);

    [Fact]
    public void ConstOperand_Folds_InAddressCheck()
    {
        var d = Single(DiagnosticCodes.InvalidRange, "const BASE = 65000\n" + C + "hr[BASE + 600] = 1\n");
        Assert.Contains("65600", d.Message);
    }

    [Fact]
    public void ConstRange_Folds_InRangeLengthCheck() =>
        Single(DiagnosticCodes.InvalidRange, "const N = 200\n" + C + "let a = hr[0..N]\nlog \"{a}\"\n");

    [Fact]
    public void ConstDuration_PassesDurationCheck_AndFoldsInHoldCheck()
    {
        Clean("const T = 1s\n" + C + "delay T\nwait hr[0] == 1 for T timeout 2s\n");
        Single(DiagnosticCodes.NotDuration, "const T = 5\n" + C + "delay T\n");
        Single(DiagnosticCodes.HoldLongerThanTimeout, "const HOLD = 3s\nconst LIMIT = 2s\n" + C + "wait hr[0] == 1 for HOLD timeout LIMIT\n");
    }

    [Fact]
    public void ConstTrue_InWhile_WarnsMS2001() =>
        Single(DiagnosticCodes.WhileTrue, "const RUN = true\n" + C + "while RUN {\n    delay 1s\n}\n");

    [Fact]
    public void SubParamWithConstName_IsMS1120()
    {
        var d = Single(DiagnosticCodes.InvalidSubName, "const LIMIT = 5\n" + C + "sub f(LIMIT) {\n    log \"{LIMIT}\"\n}\nf(1)\n");
        Assert.Contains("常數", d.Message);
    }

    // ───────────── MS1127：位置、名稱、值 ─────────────

    [Theory]
    [InlineData("if true {\n    const X = 1\n}\n")]
    [InlineData("sub f() {\n    const X = 1\n}\nf()\n")]
    [InlineData("log \"a\"\nfinally {\n    const X = 1\n}\n")]
    public void NotTopLevel_IsMS1127(string body)
    {
        var d = Single(DiagnosticCodes.InvalidConst, C + body);
        Assert.Contains("最上層", d.Message);
    }

    [Theory]
    [InlineData("const X = hr[0]\n", "讀取位址")]
    [InlineData("const X = elapsed\n", "elapsed")]
    [InlineData("const X = \"a{1}\"\n", "插值")]
    [InlineData("const X = Y + 1\nconst Y = 2\n", "後面才宣告")]
    [InlineData("const X = X + 1\n", "自己")]
    [InlineData("const X = nope\n", "未定義")]
    [InlineData("const X = 1 / 0\n", "算不出來")]
    [InlineData("const X = 9223372036854775807 + 1\n", "算不出來")]
    [InlineData("const X = 1 + \"a\"\n", "算不出來")]
    public void BadValue_IsMS1127(string decls, string fragment)
    {
        var d = Single(DiagnosticCodes.InvalidConst, decls + C + "log \"{X}\"\n");
        Assert.Contains(fragment, d.Message);
        Assert.DoesNotContain(Diags(decls + C + "log \"{X}\"\n"), x => x.Code == DiagnosticCodes.UnusedVariable);
    }

    [Fact]
    public void ValueUsesVariable_IsMS1127()
    {
        var d = Single(DiagnosticCodes.InvalidConst, C + "let v = 1\nconst X = v\nlog \"{X} {v}\"\n");
        Assert.Contains("變數 'v'", d.Message);
    }

    [Fact]
    public void ValueCallsSub_IsMS1127() =>
        Assert.Contains(Diags("sub f() {\n    return 1\n}\nconst X = f()\n" + C + "log \"{X}\"\n"),
            d => d.Code == DiagnosticCodes.InvalidConst && d.Message.Contains("呼叫"));

    [Theory]
    [InlineData("const X = 1\nconst X = 2\n" + C + "log \"{X}\"\n", "重複")]
    [InlineData("connect tcp \"h\" as X\nconst X = 1\nX.hr[0] = 1\n", "裝置")]
    [InlineData("sub X() {\n    log \"a\"\n}\nconst X = 1\n" + C + "X()\n", "副程式")]
    [InlineData("const error_code = 1\n" + C + "log \"{error_code}\"\n", "錯誤變數")]
    public void NameConflict_IsMS1127(string src, string fragment)
    {
        var d = Single(DiagnosticCodes.InvalidConst, src);
        Assert.Contains(fragment, d.Message);
    }

    [Fact]
    public void CallingConst_IsMS1120()
    {
        var d = Single(DiagnosticCodes.InvalidSubName, "const X = 1\n" + C + "X()\n");
        Assert.Contains("是常數", d.Message);
    }

    // ───────────── MS1128：重新指定 ─────────────

    [Fact]
    public void LetConst_IsMS1128()
    {
        var d = Single(DiagnosticCodes.AssignToConst, "const MODE = 1\n" + C + "let MODE = 2\n");
        Assert.Contains("第 1 行", d.Message);
        Assert.Equal(3, d.Span.StartLine);
    }

    [Fact]
    public void LetConstInsideSub_IsMS1128() =>
        Single(DiagnosticCodes.AssignToConst, "const MODE = 1\n" + C + "sub f() {\n    let MODE = 2\n}\nf()\n");

    [Fact]
    public void RepeatIndexConst_IsMS1128() =>
        Single(DiagnosticCodes.AssignToConst, "const I = 1\n" + C + "repeat 2 as I {\n    delay 1ms\n}\n");

    // ───────────── MS2003 ─────────────

    [Fact]
    public void UnusedConst_WarnsMS2003()
    {
        var d = Single(DiagnosticCodes.UnusedVariable, "const UNUSED = 1\n" + C + "hr[0] = 1\n");
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.Contains("常數 'UNUSED'", d.Message);
    }

    [Fact]
    public void ConstUsedOnlyByAnotherConst_CountsAsUsed()
    {
        var d = Single(DiagnosticCodes.UnusedVariable, "const A = 1\nconst B = A + 1\n" + C + "hr[0] = 1\n");
        Assert.Contains("'B'", d.Message);
    }

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Format_ConstLikeLet() =>
        Assert.Equal("const A = [1, 2, 3]\nconst T = -5s\n", ScriptFormatter.Format("const   A=[1,2 ,3]\nconst  T=-5s\n").Text);

    // ───────────── 自動完成 ─────────────

    private static List<CompletionItem> Items(string src)
    {
        int i = src.IndexOf('▌');
        return ScriptCompletion.Complete(src.Remove(i, 1), i)?.Items.ToList() ?? [];
    }

    private static List<string> Texts(string src) => Items(src).Select(x => x.Text).ToList();

    [Fact]
    public void Completion_ConstKeyword_OnlyAtTopLevel()
    {
        Assert.Contains("const", Texts(C + "▌"));
        Assert.DoesNotContain("const", Texts(C + "if true {\n    ▌"));
        Assert.DoesNotContain("const", Texts(C + "sub f() {\n    ▌"));
        Assert.True(CompletionCatalog.Keywords.ContainsKey("const"));
    }

    [Fact]
    public void Completion_ConstNames_InExpressions_IncludingSubs_AndDeclaredLater()
    {
        var items = Items(C + "let a = ▌\nconst LIMIT = 5\n");
        Assert.Contains(items, x => x is { Text: "LIMIT", Kind: CompletionKind.Constant });
        Assert.Contains("LIMIT", Texts("const LIMIT = 5\n" + C + "sub f() {\n    expect hr[0] < ▌"));
    }

    [Fact]
    public void Completion_ConstValue_OffersOnlyConstants()
    {
        var t = Texts("const A = 1\n" + C + "let v = 2\nconst B = ▌");
        Assert.Contains("A", t);
        Assert.Contains("ON", t);
        Assert.DoesNotContain("v", t);
        Assert.DoesNotContain("hr", t);
        Assert.DoesNotContain("elapsed", t);
        Assert.DoesNotContain("B", t);                   // 游標所在那一行的名稱不列
    }
}
