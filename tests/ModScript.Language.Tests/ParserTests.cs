using ModScript.Language;
using ModScript.Language.Ast;

namespace ModScript.Language.Tests;

public class ParserTests
{
    internal static ScriptNode ParseOk(string src)
    {
        var r = ScriptParser.Parse(src);
        Assert.True(r.Script is not null, "parse 失敗：" + string.Join("\n", r.Diagnostics));
        Assert.DoesNotContain(r.Diagnostics, d => d.IsError);
        return r.Script!;
    }

    internal static IReadOnlyList<Diagnostic> ParseErrors(string src)
    {
        var r = ScriptParser.Parse(src);
        Assert.Null(r.Script);
        Assert.NotEmpty(r.Diagnostics);
        Assert.All(r.Diagnostics, d => Assert.Equal(DiagnosticCodes.SyntaxError, d.Code));
        return r.Diagnostics;
    }

    private static T Single<T>(string src) where T : Stmt => Assert.IsType<T>(Assert.Single(ParseOk(src).Body));

    private static Expr ExprOf(string exprSrc) => Single<LetStmt>($"let x = {exprSrc}").Value;

    public static string ExamplesDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "examples"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "examples");
        }
    }

    // ───────────── 範例與每種陳述句 ─────────────

    [Fact]
    public void SpecExample_Parses()
    {
        var s = ParseOk(File.ReadAllText(Path.Combine(ExamplesDir, "spec_example.mbs")));
        Assert.Equal(13, s.Body.Count);
        Assert.NotNull(s.Finally);
        Assert.IsType<WriteStmt>(Assert.Single(s.Finally!.Body.Statements));
    }

    [Fact]
    public void ConnectTcp()
    {
        var c = Single<ConnectStmt>("connect tcp \"10.0.0.1:1502\" unit 3 timeout 2s");
        Assert.Equal(TransportKind.Tcp, c.Transport);
        Assert.Equal("10.0.0.1:1502", c.Target.PlainText);
        Assert.Equal(["unit", "timeout"], c.Options.Select(o => o.Key));
        Assert.Equal(3L, ((IntLiteral)c.Options[0].Literal!).Value);
        Assert.Equal(TimeSpan.FromSeconds(2), ((DurationLiteral)c.Options[1].Literal!).Value);
    }

    [Fact]
    public void ConnectRtu_WithNamedParity()
    {
        var c = Single<ConnectStmt>("connect rtu \"COM3\" baud 19200 parity E stopbits 2 unit 5");
        Assert.Equal(TransportKind.Rtu, c.Transport);
        var parity = c.Options.Single(o => o.Key == "parity");
        Assert.Equal("E", parity.Name);
        Assert.Null(parity.Literal);
    }

    [Fact]
    public void Unit() => Assert.IsType<IntLiteral>(Single<UnitStmt>("unit 2").Value);

    [Fact]
    public void Option_NameAndLiteral()
    {
        var o = Single<OptionStmt>("option byteorder = CDAB");
        Assert.Equal(("byteorder", "CDAB"), (o.Key, o.Name));
        var w = Single<OptionStmt>("option wait_every = 50ms");
        Assert.IsType<DurationLiteral>(w.Literal);
    }

    [Fact]
    public void Write_AllForms()
    {
        var s = ParseOk("coil[0] = ON\nhr[100] = 1234\nhr[200]:f32 = 3.14\nhr[300..303] = [1, 2, 3, 4]\nhr[5].3 = 1");
        var w = s.Body.Cast<WriteStmt>().ToList();
        Assert.Equal(AddressSpace.Coil, w[0].Target.Space);
        Assert.Equal(DataType.F32, w[2].Target.Type);
        Assert.True(w[3].Target.IsRange);
        Assert.IsType<ArrayExpr>(w[3].Value);
        Assert.Equal(3, w[4].Target.Bit);
    }

    [Fact]
    public void Let() => Assert.Equal("speed", Single<LetStmt>("let speed = ir[10]:i32").Name);

    [Fact]
    public void Wait_AllClauses()
    {
        var w = Single<WaitStmt>("wait hr[100].3 == 1 every 100ms timeout 5s else fail \"x\"");
        Assert.IsType<DurationLiteral>(w.Every);
        Assert.IsType<DurationLiteral>(w.Timeout);
        Assert.Equal("x", w.ElseFail!.Message!.PlainText);
    }

    [Fact]
    public void Wait_TimeoutOnly()
    {
        var w = Single<WaitStmt>("wait di[0] timeout 3s");
        Assert.Null(w.Every);
        Assert.Equal(TimeSpan.FromSeconds(3), ((DurationLiteral)w.Timeout!).Value);
    }

    [Fact]
    public void Delay_Expect_Fail_Log()
    {
        var s = ParseOk("delay 500ms\nexpect di[5] == ON else fail \"門沒關\"\nfail\nfail \"boom\"\nlog \"hi\"");
        Assert.IsType<DelayStmt>(s.Body[0]);
        Assert.Equal("門沒關", ((ExpectStmt)s.Body[1]).ElseFail!.Message!.PlainText);
        Assert.Null(((FailStmt)s.Body[2]).Message);
        Assert.Equal("boom", ((FailStmt)s.Body[3]).Message!.PlainText);
        Assert.IsType<LogStmt>(s.Body[4]);
    }

    [Fact]
    public void If_ElseIf_Else_OnSameLineAsBrace()
    {
        var i = Single<IfStmt>("if x > 1 {\n  log \"a\"\n} else if x > 0 {\n  log \"b\"\n} else {\n  log \"c\"\n}");
        Assert.Equal(2, i.Branches.Count);
        Assert.NotNull(i.Else);
        Assert.Equal(3, i.Branches[1].Span.StartLine);
    }

    [Fact]
    public void Else_OnNextLine_IsSyntaxError()
    {
        var d = ParseErrors("if x {\n  log \"a\"\n}\nelse {\n  log \"b\"\n}");
        Assert.Contains(d, x => x.Span.StartLine == 4);
    }

    [Fact]
    public void Repeat_While_Loop_Break()
    {
        var s = ParseOk("repeat 10 as i {\n  break\n}\nwhile hr[0] < 5 timeout 2s {\n  delay 1s\n}\nloop {\n  delay 1s\n}");
        var r = (RepeatStmt)s.Body[0];
        Assert.Equal("i", r.IndexName);
        Assert.IsType<BreakStmt>(r.Body.Statements[0]);
        Assert.NotNull(((WhileStmt)s.Body[1]).Timeout);
        Assert.IsType<LoopStmt>(s.Body[2]);
    }

    [Fact]
    public void Finally_MustBeLast()
    {
        ParseErrors("finally {\n  log \"x\"\n}\nlog \"after\"");
    }

    // ───────────── 詞法與運算式 ─────────────

    [Fact]
    public void Range_ZeroDotDotThree_IsIntDotDotInt()
    {
        var r = Assert.IsType<RegRef>(ExprOf("hr[0..3]"));
        Assert.Equal(0L, Assert.IsType<IntLiteral>(r.Index).Value);
        Assert.Equal(3L, Assert.IsType<IntLiteral>(r.RangeEnd).Value);
    }

    [Fact]
    public void Range_WithType()
    {
        var r = Assert.IsType<RegRef>(ExprOf("hr[0..3]:f32"));
        Assert.Equal(DataType.F32, r.Type);
    }

    [Fact]
    public void Not_BindsLooserThanComparison()
    {
        var u = Assert.IsType<UnaryExpr>(ExprOf("not a == b"));
        Assert.Equal(UnaryOp.Not, u.Op);
        Assert.Equal(BinaryOp.Eq, Assert.IsType<BinaryExpr>(u.Operand).Op);
    }

    [Fact]
    public void Not_BindsTighterThanAnd()
    {
        var b = Assert.IsType<BinaryExpr>(ExprOf("not a and b"));
        Assert.Equal(BinaryOp.And, b.Op);
        Assert.IsType<UnaryExpr>(b.Left);
    }

    [Theory]
    [InlineData("1 + 2 * 3", BinaryOp.Add)]
    [InlineData("1 * 2 + 3", BinaryOp.Add)]
    [InlineData("1 << 2 + 3", BinaryOp.Shl)]
    [InlineData("a | b & c", BinaryOp.BitOr)]
    [InlineData("a & b == c", BinaryOp.Eq)]
    [InlineData("a and b or c", BinaryOp.Or)]
    [InlineData("a or b and c", BinaryOp.Or)]
    public void Precedence_TopOperator(string src, BinaryOp top) =>
        Assert.Equal(top, Assert.IsType<BinaryExpr>(ExprOf(src)).Op);

    [Fact]
    public void UnaryMinus_BindsTighterThanMul()
    {
        var b = Assert.IsType<BinaryExpr>(ExprOf("-a * b"));
        Assert.Equal(BinaryOp.Mul, b.Op);
        Assert.IsType<UnaryExpr>(b.Left);
    }

    [Fact]
    public void Literals()
    {
        Assert.Equal(255L, ((IntLiteral)ExprOf("0x00FF")).Value);
        Assert.Equal(3.14, ((FloatLiteral)ExprOf("3.14")).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), ((DurationLiteral)ExprOf("2m")).Value);
        Assert.Equal(TimeSpan.FromMilliseconds(500), ((DurationLiteral)ExprOf("500ms")).Value);
        Assert.True(((BoolLiteral)ExprOf("ON")).Value);
        Assert.False(((BoolLiteral)ExprOf("false")).Value);
    }

    [Fact]
    public void Comments_And_CrLf()
    {
        var s = ParseOk("// head\r\nlet a = 1 # tail\r\n\r\nlog \"{a}\"\r\n");
        Assert.Equal(2, s.Body.Count);
        Assert.Equal(4, s.Body[1].Span.StartLine);
    }

    [Fact]
    public void Spans_AreOneBased()
    {
        var w = Single<WriteStmt>("  hr[1] = 2");
        Assert.Equal(new SourceSpan(1, 3, 1, 12), w.Span);
    }

    // ───────────── 字串與插值 ─────────────

    [Fact]
    public void String_EscapesAndBraces()
    {
        var log = Single<LogStmt>("log \"a\\\"b\\\\c\\n {{x}}\"");
        Assert.Equal("a\"b\\c\n {x}", log.Message.PlainText);
    }

    [Fact]
    public void Interpolation_ParsesExpressions()
    {
        var log = ParseOk("let speed = 1\nlog \"speed = {speed * 2}, raw={hr[1]:i16}\"").Body[1] as LogStmt;
        var parts = log!.Message.Parts;
        Assert.Equal(4, parts.Count);
        Assert.Equal("speed = ", ((TextPart)parts[0]).Text);
        Assert.IsType<BinaryExpr>(((ExprPart)parts[1]).Expr);
        Assert.IsType<RegRef>(((ExprPart)parts[3]).Expr);
        // 插值內運算式的位置換算回原始檔
        Assert.Equal(new SourceSpan(2, 15, 2, 24), ((ExprPart)parts[1]).Expr.Span);
    }

    [Fact]
    public void Interpolation_ErrorPosition_MapsToOriginalFile()
    {

        var d = ParseErrors("let a = 1\nlog \"value {a + } end\"");
        var e = Assert.Single(d);
        Assert.Equal(2, e.Span.StartLine);
        Assert.Equal(17, e.Span.StartCol);   // 插值內運算式不完整，指向 } 的位置
    }

    [Fact]
    public void Interpolation_BadToken_ErrorPosition()
    {
        var d = ParseErrors("log \"x={a @ b}\"");
        var e = d[0];
        Assert.Equal((1, 11), (e.Span.StartLine, e.Span.StartCol));
    }

    [Fact]
    public void Interpolation_UnclosedBrace()
    {
        var e = Assert.Single(ParseErrors("log \"x={a\""));
        Assert.Equal((1, 8), (e.Span.StartLine, e.Span.StartCol));
    }

    // ───────────── 常見錯誤 ─────────────

    [Fact]
    public void MissingCloseBrace_PointsAtOpeningBrace()
    {
        var d = ParseErrors("connect tcp \"h\"\nrepeat 3 {\n  hr[0] = 1\n\nlog \"done\"\n");
        var e = Assert.Single(d);
        Assert.Equal((2, 10), (e.Span.StartLine, e.Span.StartCol));
        Assert.Contains("'}'", e.Message);
    }

    [Fact]
    public void UnknownKeyword_PointsAtWord()
    {
        var d = ParseErrors("let a = 1\n  wiat hr[0] == 1\n");
        var e = d[0];
        Assert.Equal((2, 3), (e.Span.StartLine, e.Span.StartCol));
        Assert.Contains("wiat", e.Message);
    }

    [Fact]
    public void UnknownCharacter()
    {
        var e = ParseErrors("let a = 1 @ 2")[0];
        Assert.Equal((1, 11), (e.Span.StartLine, e.Span.StartCol));
    }

    [Fact]
    public void TwoStatementsOnOneLine_IsError()
    {
        var e = ParseErrors("let a = 1 let b = 2")[0];
        Assert.Equal(1, e.Span.StartLine);
    }

    [Fact]
    public void KeywordAsVariable_IsError() => ParseErrors("let loop = 1");

    [Fact]
    public void IntegerOverflow_IsError() => ParseErrors("let a = 99999999999999999999");

    // x = … 是指定（D-058）；其他寫法照舊是未知的陳述句
    [Theory]
    [InlineData("let n = 0\nn + 1\n")]        // 沒有 =：照舊是未知的陳述句
    [InlineData("let n = 0\nn + = 1\n")]      // + 和 = 中間有空白：不是 +=
    [InlineData("wiat hr[0] == 1\n")]
    public void NotAssignment_KeepsUnknownStatement(string src)
    {
        var d = ScriptParser.Parse(src).Diagnostics;
        Assert.Contains("未知的陳述句或關鍵字", d[0].Message);
    }
}
