using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;

namespace ModScript.Language.Tests;

/// <summary>副程式（D-051）的語法、靜態檢查、格式化與自動完成。</summary>
public class SubroutineLanguageTests
{
    private const string C = "connect tcp \"h\"\n";
    private const string Two = "connect tcp \"10.0.0.1\" as plc\nconnect rtu \"COM3\" baud 19200 unit 3 as meter\n";

    private static IReadOnlyList<Diagnostic> Diags(string src) => ScriptCompiler.Compile(src).Diagnostics;

    private static Diagnostic Single(string code, string src) => Assert.Single(Diags(src), d => d.Code == code);

    private static void None(string code, string src) => Assert.DoesNotContain(Diags(src), d => d.Code == code);

    private static void Clean(string src)
    {
        var d = Diags(src);
        Assert.True(d.Count == 0, string.Join("\n", d));
    }

    // ───────────── 語法 ─────────────

    [Fact]
    public void Parse_SubDecl_Call_Return()
    {
        var r = ScriptParser.Parse(C + "sub f(a, dev) {\n    return a + 1\n}\nf(1, x)\nlet y = f(2, x)\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var sub = Assert.IsType<SubDecl>(r.Script!.Body[1]);
        Assert.Equal(("f", 2, 5), (sub.Name, sub.NameSpan.StartLine, sub.NameSpan.StartCol));
        Assert.Equal(["a", "dev"], sub.Params.Select(p => p.Name));
        Assert.Equal((2, 4), (sub.Span.StartLine, sub.Span.EndLine));
        var ret = Assert.IsType<ReturnStmt>(Assert.Single(sub.Body.Statements));
        Assert.IsType<BinaryExpr>(ret.Value);

        var call = Assert.IsType<CallStmt>(r.Script.Body[2]).Call;
        Assert.Equal(("f", 2), (call.Name, call.Args.Count));
        Assert.IsType<VarExpr>(call.Args[1]);
        var let = Assert.IsType<LetStmt>(r.Script.Body[3]);
        Assert.Equal("f", Assert.IsType<CallExpr>(let.Value).Name);
    }

    [Fact]
    public void Parse_EmptyParams_And_BareReturn()
    {
        var r = ScriptParser.Parse(C + "sub f() {\n    return\n}\nf()\n");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var sub = Assert.IsType<SubDecl>(r.Script!.Body[1]);
        Assert.Empty(sub.Params);
        Assert.Null(Assert.IsType<ReturnStmt>(sub.Body.Statements[0]).Value);
    }

    [Fact]
    public void Parse_CallInsideExpression_ParsesThenAnalyzerRejects()
    {
        // 文法允許，讓靜態檢查給出清楚的訊息（MS1121），而不是語法錯誤
        Assert.False(ScriptParser.Parse(C + "sub f() {\n    return 1\n}\nif f() > 0 {\n    log \"a\"\n}\n").HasErrors);
    }

    [Theory]
    [InlineData("let sub = 1")]                               // 保留字
    [InlineData("let return = 1")]
    [InlineData("sub f( {\n}")]
    [InlineData("sub (a) {\n}")]
    [InlineData("log \"a\"\nfinally {\n    hr[0] = 0\n}\nsub f() {\n}")]   // finally 之後
    public void Parse_Errors(string src) => Assert.True(ScriptParser.Parse(C + src).HasErrors);

    // ───────────── 靜態檢查：正常的寫法 ─────────────

    [Fact]
    public void Analyzer_ValidScript_HasNoDiagnostics() => Clean(Two + """
        sub copy(src, dst, n) {
            repeat n as i {
                dst.hr[i] = src.ir[i]
            }
        }

        sub average(dev, addr, n) {
            let sum = 0
            repeat n {
                let sum = sum + dev.ir[addr]
                delay 10ms
            }
            return sum / n
        }

        sub forward(d) {
            copy(meter, d, 2)                          // 裝置參數原樣傳給另一個裝置參數
        }

        copy(meter, plc, 4)
        forward(plc)
        let a = average(meter, 0, 3)
        plc.hr[100] = a
        """.Replace("\r\n", "\n") + "\n");

    [Fact]
    public void Analyzer_CallBeforeDefinition_IsAllowed() =>
        Clean(C + "f(1)\nsub f(x) {\n    hr[0] = x\n}\n");

    [Fact]
    public void Analyzer_ValueSub_CanBeCalledAsStatement() =>
        Clean(C + "sub f() {\n    return hr[0]\n}\nf()\n");

    // ───────────── MS1120：名稱 ─────────────

    [Theory]
    [InlineData("g(1)", "未定義的副程式 'g'")]
    [InlineData("f(1, 2)", "需要 1 個引數，這裡有 2 個")]
    [InlineData("f()", "需要 1 個引數，這裡有 0 個")]
    public void MS1120_Calls(string call, string message)
    {
        var d = Single(DiagnosticCodes.InvalidSubName, C + "sub f(x) {\n    hr[0] = x\n}\n" + call + "\n");
        Assert.Contains(message, d.Message);
    }

    [Fact]
    public void MS1120_DuplicateSub()
    {
        var d = Single(DiagnosticCodes.InvalidSubName, C + "sub f() {\n    hr[0] = 1\n}\nsub f() {\n    hr[0] = 2\n}\nf()\n");
        Assert.Equal(5, d.Span.StartLine);
        Assert.Contains("第 2 行", d.Message);
    }

    [Theory]
    [InlineData("connect tcp \"h\" as f\nsub f() {\n    f.hr[0] = 1\n}\nf()\n")]      // 和裝置同名
    [InlineData(C + "let f = 1\nsub f() {\n    hr[0] = f\n}\nf()\n")]                 // 和變數同名
    [InlineData(C + "sub f(x, x) {\n    hr[0] = x\n}\nf(1, 2)\n")]                     // 參數重名
    [InlineData("connect tcp \"h\" as plc\nsub f(plc) {\n    plc.hr[0] = 1\n}\nf(plc)\n")]   // 參數和裝置同名
    [InlineData(C + "sub g() {\n    hr[0] = 1\n}\nsub f(g) {\n    hr[0] = g\n}\nf(1)\ng()\n")]   // 參數和副程式同名
    [InlineData(C + "sub error_code() {\n    hr[0] = 1\n}\nerror_code()\n")]
    public void MS1120_NameConflicts(string src) =>
        Assert.Contains(Diags(src), d => d.Code == DiagnosticCodes.InvalidSubName);

    [Fact]
    public void MS1120_CallingVariable_SaysItIsAVariable()
    {
        var d = Single(DiagnosticCodes.InvalidSubName, C + "let x = 1\nx(1)\n");
        Assert.Contains("'x' 是變數", d.Message);
    }

    // ───────────── MS1121：呼叫的位置 ─────────────

    [Theory]
    [InlineData("if f() > 0 {\n    log \"a\"\n}")]
    [InlineData("wait f() == 1 timeout 1s")]
    [InlineData("expect f() == 1")]
    [InlineData("hr[0] = f()")]
    [InlineData("let y = f() + 1")]
    [InlineData("log \"{f()}\"")]
    [InlineData("delay 1s * f()")]
    public void MS1121_CallInsideExpression(string stmt)
    {
        var d = Single(DiagnosticCodes.CallNotAllowedHere, C + "sub f() {\n    return hr[0]\n}\n" + stmt + "\n");
        Assert.Equal(5, d.Span.StartLine);
    }

    [Fact]
    public void MS1121_NestedCallAndReturnCall()
    {
        var src = C + "sub f(x) {\n    return x\n}\nsub g() {\n    return f(1)\n}\nf(f(1))\nlet y = g()\nlog \"{y}\"\n";
        Assert.Equal(2, Diags(src).Count(d => d.Code == DiagnosticCodes.CallNotAllowedHere));
    }

    // ───────────── 範圍 ─────────────

    [Fact]
    public void Scope_SubCannotSeeMainVariables()
    {
        var d = Single(DiagnosticCodes.UndeclaredVariable, C + "let limit = 900\nsub f() {\n    expect ir[0] < limit\n}\nf()\nlog \"{limit}\"\n");
        Assert.Contains("副程式看不到主程式的變數", d.Message);
    }

    [Fact]
    public void Scope_MainCannotSeeSubVariables() =>
        Single(DiagnosticCodes.UndeclaredVariable, C + "sub f() {\n    let x = hr[0]\n    hr[1] = x\n}\nf()\nlog \"{x}\"\n");

    [Fact]
    public void Scope_ParamsAreLocal_AndLetReassignsParam() =>
        Clean(C + "sub f(x) {\n    let x = x + 1\n    hr[0] = x\n}\nlet x = 5\nf(x)\nlog \"{x}\"\n");

    [Fact]
    public void MS2003_UnusedParam()
    {
        var d = Single(DiagnosticCodes.UnusedVariable, C + "sub f(x, y) {\n    hr[0] = x\n}\nf(1, 2)\n");
        Assert.Contains("'y'", d.Message);
    }

    // ───────────── MS1122：裝置參數 ─────────────

    [Theory]
    [InlineData("sub f(dev) {\n    dev.hr[0] = 1\n    log \"{dev}\"\n}\nf(plc)")]          // 裝置參數當值
    [InlineData("sub f(dev) {\n    dev.hr[0] = 1\n    let dev = 1\n}\nf(plc)")]            // 指定裝置參數
    [InlineData("sub f(dev) {\n    dev.hr[0] = 1\n}\nf(1)")]                              // 傳數字給裝置參數
    [InlineData("sub f(dev) {\n    dev.hr[0] = 1\n}\nlet x = 1\nf(x)\nlog \"{x}\"")]      // 傳變數給裝置參數
    [InlineData("sub f(x) {\n    plc.hr[0] = x\n}\nf(meter)")]                            // 裝置傳給一般參數
    public void MS1122_DeviceParams(string body) =>
        Assert.Contains(Diags(Two + body + "\n"), d => d.Code == DiagnosticCodes.InvalidDeviceParam);

    [Fact]
    public void DeviceParam_IsInferredThroughCalls()
    {
        var src = Two + "sub inner(d) {\n    d.hr[0] = 1\n}\nsub outer(x) {\n    inner(x)\n}\nouter(plc)\n";
        Clean(src);
        var table = SubTable.Build(ScriptParser.Parse(src).Script!);
        Assert.True(table.IsDeviceParam(table.Find("outer")!, 0));
    }

    [Fact]
    public void MS1108_DeviceArgumentBeforeConnect()
    {
        var src = "sub f(d) {\n    d.hr[0] = 1\n}\nf(plc)\nconnect tcp \"h\" as plc\n";
        var d = Single(DiagnosticCodes.ModbusBeforeConnect, src);
        Assert.Equal(4, d.Span.StartLine);
    }

    [Fact]
    public void MS1108_NotReportedInsideSubBody() =>
        None(DiagnosticCodes.ModbusBeforeConnect, "sub f() {\n    plc.hr[0] = 1\n}\nconnect tcp \"h\" as plc\nf()\n");

    [Fact]
    public void MS1117_UnknownDeviceInsideSub() =>
        Single(DiagnosticCodes.InvalidDeviceName, C + "sub f(x) {\n    hr[0] = x\n    nope.hr[0] = 1\n}\nf(1)\n");

    [Fact]
    public void MS1118_StillAppliesInsideSub() =>
        Single(DiagnosticCodes.NoDefaultDevice, "connect tcp \"h\" as plc\nsub f() {\n    hr[0] = 1\n}\nf()\n");

    // ───────────── MS1123：return ─────────────

    [Theory]
    [InlineData("return")]
    [InlineData("log \"a\"\nfinally {\n    return\n}")]
    public void MS1123_ReturnOutsideSub(string src) => Single(DiagnosticCodes.InvalidReturn, C + src + "\n");

    [Fact]
    public void MS1123_MixedReturns()
    {
        var d = Single(DiagnosticCodes.InvalidReturn, C + "sub f() {\n    if hr[0] > 1 {\n        return\n    }\n    return 1\n}\nf()\n");
        Assert.Equal(4, d.Span.StartLine);
    }

    [Fact]
    public void MS1123_LetFromSubWithoutValue()
    {
        var d = Single(DiagnosticCodes.InvalidReturn, C + "sub f() {\n    hr[0] = 1\n}\nlet x = f()\nlog \"{x}\"\n");
        Assert.Contains("沒有回傳值", d.Message);
    }

    // ───────────── MS1124：遞迴 ─────────────

    [Fact]
    public void MS1124_DirectRecursion()
    {
        var d = Single(DiagnosticCodes.RecursiveCall, C + "sub f() {\n    hr[0] = 1\n    f()\n}\nf()\n");
        Assert.Equal(4, d.Span.StartLine);
    }

    [Fact]
    public void MS1124_IndirectRecursion()
    {
        var src = C + "sub a() {\n    hr[0] = 1\n    b()\n}\nsub b() {\n    a()\n}\na()\n";
        Assert.Equal(2, Diags(src).Count(d => d.Code == DiagnosticCodes.RecursiveCall));
    }

    // ───────────── MS1125：位置與不能用的陳述句 ─────────────

    [Theory]
    [InlineData("connect tcp \"h2\"")]
    [InlineData("option byteorder = CDAB")]
    [InlineData("unit 2")]
    public void MS1125_StatementsNotAllowedInSub(string stmt) =>
        Single(DiagnosticCodes.InvalidInSub, C + "sub f() {\n    hr[0] = 1\n    " + stmt + "\n}\nf()\n");

    [Theory]
    [InlineData("if true {\n    sub g() {\n        hr[0] = 1\n    }\n}")]
    [InlineData("sub f() {\n    sub g() {\n        hr[0] = 1\n    }\n    hr[0] = 1\n}\nf()")]
    [InlineData("log \"a\"\nfinally {\n    sub g() {\n        hr[0] = 1\n    }\n}")]
    public void MS1125_NestedSub(string src) =>
        Assert.Contains(Diags(C + src + "\n"), d => d.Code == DiagnosticCodes.InvalidInSub);

    // ───────────── 迴圈、catch 不跨過副程式 ─────────────

    [Fact]
    public void MS1107_BreakInSubWithoutOwnLoop() =>
        Single(DiagnosticCodes.BreakOutsideLoop, C + "sub f() {\n    hr[0] = 1\n    break\n}\nloop {\n    f()\n}\n");

    [Fact]
    public void MS1116_RetryInSubWithoutOwnCatch() =>
        Single(DiagnosticCodes.RetryOutsideCatch,
            C + "sub f() {\n    hr[0] = 1\n    retry\n}\ntry {\n    hr[0] = 1\n} catch {\n    delay 1s\n    f()\n}\n");

    // ───────────── MS1111 / MS2002 間接適用 ─────────────

    [Theory]
    [InlineData("loop {\n        delay 1s\n    }", "loop")]
    [InlineData("while hr[0] == 0 {\n        delay 1s\n    }", "while")]
    [InlineData("wait hr[0] == 1", "沒有 timeout 的 wait")]
    public void MS1111_SubCalledFromFinally(string stmt, string what)
    {
        var src = C + "sub g() {\n    " + stmt + "\n}\nsub f() {\n    g()\n}\nlog \"a\"\nfinally {\n    f()\n}\n";
        var d = Single(DiagnosticCodes.InvalidInFinally, src);
        Assert.Equal(3, d.Span.StartLine);
        Assert.Contains(what, d.Message);
        Assert.Contains("'g'", d.Message);
    }

    [Fact]
    public void MS1111_NotAppliedToSubCalledOnlyFromMain() =>
        None(DiagnosticCodes.InvalidInFinally, C + "sub f() {\n    wait hr[0] == 1\n}\nf()\nfinally {\n    hr[0] = 0\n}\n");

    [Fact]
    public void MS2002_CallToBlockingSub_CountsAsBlocking() =>
        None(DiagnosticCodes.LoopWithoutBlocking, C + "sub tick() {\n    delay 100ms\n}\nloop {\n    tick()\n}\n");

    [Fact]
    public void MS2002_CallToNonBlockingSub_IsBusyLoop() =>
        Single(DiagnosticCodes.LoopWithoutBlocking, C + "sub f(x) {\n    log \"{x}\"\n}\nrepeat 3 as i {\n    f(i)\n}\n");

    [Fact]
    public void MS2002_LetFromBlockingSub_CountsAsBlocking() =>
        None(DiagnosticCodes.LoopWithoutBlocking, C + "sub f() {\n    return hr[0]\n}\nloop {\n    let v = f()\n    log \"{v}\"\n}\n");

    // ───────────── MS2005 ─────────────

    [Fact]
    public void MS2005_UnusedSub()
    {
        var d = Single(DiagnosticCodes.UnusedSub, C + "sub f() {\n    hr[0] = 1\n}\nhr[1] = 1\n");
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.Equal((2, 5), (d.Span.StartLine, d.Span.StartCol));
    }

    [Fact]
    public void MS2005_SubOnlyCalledFromUnusedSub()
    {
        var d = Diags(C + "sub a() {\n    b()\n}\nsub b() {\n    hr[0] = 1\n}\nhr[1] = 1\n").Where(x => x.Code == DiagnosticCodes.UnusedSub).ToList();
        Assert.Equal(2, d.Count);
        Assert.Contains(d, x => x.Message == "副程式 'a' 沒有被呼叫");
        Assert.Contains(d, x => x.Message == "副程式 'b' 只被沒有使用的副程式呼叫，不會執行");
    }

    [Fact]
    public void MS2005_IndirectCallFromMainOrFinallyCounts()
    {
        Clean(C + "sub a() {\n    b()\n}\nsub b() {\n    hr[0] = 1\n}\na()\n");
        Clean(C + "sub a() {\n    b()\n}\nsub b() {\n    hr[0] = 1\n}\nhr[1] = 1\nfinally {\n    a()\n}\n");
    }

    // ───────────── 位址範圍與 option addressing ─────────────

    [Fact]
    public void Addressing_SubUsesOptionInForceAtCall()
    {
        // 呼叫時還是 zero_based：hr[0] 合法，即使後面改成 one_based
        Clean(C + "sub f() {\n    hr[0] = 1\n}\nf()\noption addressing = one_based\nhr[1] = 1\n");
        // 呼叫時是 one_based：hr[0] 不合法
        var d = Single(DiagnosticCodes.InvalidRange, C + "option addressing = one_based\nsub f() {\n    hr[0] = 1\n}\nf()\n");
        Assert.Contains("1–65536", d.Message);
    }

    [Fact]
    public void Addressing_SubCalledUnderBothModes_MustBeValidInBoth()
    {
        var src = C + "sub f(a) {{\n    hr[{0}] = a\n}}\nf(1)\noption addressing = one_based\nf(2)\n";
        Assert.Contains("1–65535", Single(DiagnosticCodes.InvalidRange, string.Format(src, 0)).Message);
        Assert.Contains("1–65535", Single(DiagnosticCodes.InvalidRange, string.Format(src, 65536)).Message);
        Clean(string.Format(src, 1));
    }

    [Fact]
    public void Addressing_IndirectCallUsesCallersMode()
    {
        // b 只經由 a 呼叫，a 在 zero_based 時呼叫
        Clean(C + "sub a() {\n    b()\n}\nsub b() {\n    hr[0] = 1\n}\na()\noption addressing = one_based\nhr[1] = 1\n");
    }

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Format_SubAndCalls()
    {
        var src = "connect tcp \"h\"\nsub   f ( a ,b ) {\nreturn a+b\n}\nlet x = f ( 1 , 2 )\nf(x,3)\n";
        var expected = "connect tcp \"h\"\nsub f(a, b) {\n    return a + b\n}\nlet x = f(1, 2)\nf(x, 3)\n";
        Assert.Equal(expected, ScriptFormatter.Format(src).Text);
    }

    [Fact]
    public void Format_KeywordBeforeParen_KeepsSpace() =>
        Assert.Equal("connect tcp \"h\"\nif (hr[0] > 1) {\n    log \"a\"\n}\n",
            ScriptFormatter.Format("connect tcp \"h\"\nif (hr[0] > 1) {\n    log \"a\"\n}\n").Text);

    // ───────────── 自動完成 ─────────────

    private static CompletionResult? At(string src)
    {
        int i = src.IndexOf('▌');
        return ScriptCompletion.Complete(src.Remove(i, 1), i);
    }

    private static List<string> Texts(string src) => At(src)?.Items.Select(i => i.Text).ToList() ?? [];

    private const string WithSub = "connect tcp \"h\" as plc\nsub start(dev, hz) {\n    dev.hr[0] = hz\n}\n";

    [Fact]
    public void Completion_StatementStart_ListsSubs_AndSubKeyword()
    {
        var t = Texts(WithSub + "▌");
        Assert.Contains("start", t);
        Assert.Contains("sub", t);
        Assert.DoesNotContain("return", t);
        Assert.Equal(CompletionKind.Subroutine, At(WithSub + "▌")!.Items.Single(i => i.Text == "start").Kind);
    }

    [Fact]
    public void Completion_InsideSub_ReturnButNoConnectOrNestedSub()
    {
        var t = Texts(WithSub + "sub g(x) {\n    ▌");
        Assert.Contains("return", t);
        Assert.DoesNotContain("connect", t);
        Assert.DoesNotContain("option", t);
        Assert.DoesNotContain("unit", t);
        Assert.DoesNotContain("sub", t);
    }

    [Fact]
    public void Completion_InsideSub_OnlyParamsAndOwnVariables()
    {
        var t = Texts("connect tcp \"h\"\nlet outer = 1\nsub g(x) {\n    let y = 2\n    hr[0] = ▌");
        Assert.Contains("x", t);
        Assert.Contains("y", t);
        Assert.DoesNotContain("outer", t);
    }

    [Fact]
    public void Completion_LoopInCallerDoesNotOfferBreakInSub() =>
        Assert.DoesNotContain("break", Texts("connect tcp \"h\"\nloop {\n    delay 1s\n}\nsub g() {\n    ▌"));

    private const string WithValueSub = WithSub + "sub speed_of(dev) {\n    if dev.hr[1] > 0 {\n        return dev.hr[1]\n    }\n    return 0\n}\n";

    [Fact]
    public void Completion_LetRhs_ListsOnlySubsWithReturnValue()
    {
        var t = Texts(WithValueSub + "let v = ▌");
        Assert.Contains("speed_of", t);
        Assert.DoesNotContain("start", t);                                     // 沒有 return 值：MS1123
        Assert.DoesNotContain("speed_of", Texts(WithValueSub + "let v = 1 + ▌"));   // 運算式中不能呼叫
        Assert.Contains("start", Texts(WithValueSub + "▌"));                   // 單獨一行可以呼叫任何 sub
    }

    [Fact]
    public void Completion_LetRhs_BareReturnAndStringBracesDoNotCount()
    {
        var src = "connect tcp \"h\"\nsub a() {\n    log \"{\"\n    return\n}\nsub b() {\n    return 1\n}\nlet v = ▌";
        var t = Texts(src);
        Assert.DoesNotContain("a", t);
        Assert.Contains("b", t);
    }

    [Fact]
    public void Completion_CallArguments_ListDevicesAndVariables()
    {
        var t = Texts(WithSub + "let speed = 10\nstart(▌");
        Assert.Contains("plc", t);
        Assert.Contains("speed", t);
    }

    [Fact]
    public void Completion_CatalogDescribesNewKeywords()
    {
        Assert.True(CompletionCatalog.Keywords.ContainsKey("sub"));
        Assert.True(CompletionCatalog.Keywords.ContainsKey("return"));
    }
}
