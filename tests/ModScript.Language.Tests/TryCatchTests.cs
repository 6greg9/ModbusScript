using ModScript.Language;
using ModScript.Language.Ast;
using static ModScript.Language.Tests.ParserTests;

namespace ModScript.Language.Tests;

/// <summary>try / catch / retry 的語法、靜態檢查與格式化（D-044）。</summary>
public class TryCatchTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static IReadOnlyList<Diagnostic> Analyze(string src)
    {
        var r = ScriptParser.Parse(src);
        Assert.True(r.Script is not null, "parse 失敗：" + string.Join("\n", r.Diagnostics));
        return Analyzer.Analyze(r.Script!);
    }

    private static IEnumerable<string> Codes(string src) => Analyze(src).Select(d => d.Code);

    // ───────────── 語法 ─────────────

    [Fact]
    public void Parse_TryWithKindsAndCatchAll()
    {
        var s = ParseOk(C + """
            try {
                hr[0] = 1
            } catch comm, fail {
                retry
            } catch check {
                log "x"
            } catch {
                log "y"
            }
            """);
        var t = Assert.IsType<TryStmt>(s.Body[1]);
        Assert.IsType<WriteStmt>(Assert.Single(t.Body.Statements));
        Assert.Equal(3, t.Catches.Count);
        Assert.Equal(new ErrorKind?[] { ErrorKind.Comm, ErrorKind.Fail }, t.Catches[0].Kinds.Select(k => k.Kind));
        Assert.IsType<RetryStmt>(Assert.Single(t.Catches[0].Body.Statements));
        Assert.Equal(ErrorKind.Check, Assert.Single(t.Catches[1].Kinds).Kind);
        Assert.True(t.Catches[2].CatchesAll);
        Assert.Equal(4, t.Catches[0].Span.StartLine);   // catch 子句從 catch 關鍵字所在的行開始
        Assert.Equal((2, 10), (t.Span.StartLine, t.Span.EndLine));
    }

    [Fact]
    public void Parse_UnknownKindIsKeptForAnalyzer()
    {
        var t = (TryStmt)ParseOk(C + "try {\n    hr[0] = 1\n} catch network {\n    log \"x\"\n}").Body[1];
        var k = Assert.Single(t.Catches[0].Kinds);
        Assert.Equal(("network", (ErrorKind?)null), (k.Name, k.Kind));
    }

    [Theory]
    [InlineData("try {\n    hr[0] = 1\n}\ncatch {\n    log \"x\"\n}")]   // catch 必須和 } 同一行
    [InlineData("try {\n    hr[0] = 1\n}")]                              // 至少一個 catch
    [InlineData("let try = 1")]                                          // 保留字
    [InlineData("let catch = 1")]
    [InlineData("let retry = 1")]
    public void Parse_Errors(string body) => ParseErrors(C + body);

    // ───────────── 靜態檢查 ─────────────

    [Fact]
    public void ValidScript_NoDiagnostics()
    {
        var d = Analyze(C + """
            let failures = 0
            try {
                connect tcp "127.0.0.1" timeout 2s
                let failures = 0
                loop {
                    wait di[0] == ON
                    coil[0] = ON
                }
            } catch comm {
                let failures = failures + 1
                log "{failures} {error_kind} {error_code} {error_line} {error_message}"
                if error_code == "MS3103" {
                    log "斷線"
                }
                delay 5s
                retry
            } catch {
                fail "停止"
            }
            finally {
                coil[0] = OFF
            }
            """);
        Assert.Empty(d);
    }

    [Fact]
    public void MS1114_AssignErrorVariableInCatch()
    {
        var d = Assert.Single(Analyze(C + "try {\n    hr[0] = 1\n} catch {\n    let error_code = \"x\"\n    log \"{error_code}\"\n}"));
        Assert.Equal((DiagnosticCodes.AssignToErrorVariable, 5), (d.Code, d.Span.StartLine));
    }

    [Fact]
    public void ErrorVariables_OutsideCatch()
    {
        // catch 外沒有這些變數（MS1101）；但可以自己宣告同名變數
        Assert.Contains(DiagnosticCodes.UndeclaredVariable, Codes(C + "try {\n    hr[0] = 1\n} catch {\n    log \"x\"\n}\nlog \"{error_code}\""));
        Assert.Empty(Analyze(C + "let error_code = 1\nlog \"{error_code}\""));
    }

    [Theory]
    [InlineData("} catch network {")]           // 未知類別
    [InlineData("} catch comm, comm {")]        // 同一個 catch 重複
    public void MS1115_InvalidKind(string catchLine)
    {
        var src = C + "try {\n    hr[0] = 1\n" + catchLine + "\n    log \"x\"\n}";
        Assert.Equal(new[] { DiagnosticCodes.InvalidCatchKind }, Codes(src));
    }

    [Fact]
    public void MS1115_DuplicateAcrossClauses_And_CatchAllNotLast()
    {
        var dup = C + "try {\n    hr[0] = 1\n} catch comm {\n    log \"a\"\n} catch check, comm {\n    log \"b\"\n}";
        var d = Assert.Single(Analyze(dup));
        Assert.Equal((DiagnosticCodes.InvalidCatchKind, 6), (d.Code, d.Span.StartLine));

        var notLast = C + "try {\n    hr[0] = 1\n} catch {\n    log \"a\"\n} catch comm {\n    log \"b\"\n}";
        d = Assert.Single(Analyze(notLast));
        Assert.Equal((DiagnosticCodes.InvalidCatchKind, 4), (d.Code, d.Span.StartLine));
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("try {\n    retry\n} catch {\n    delay 1s\n}")]   // try 區塊內不算在 catch 內
    public void MS1116_RetryOutsideCatch(string body) =>
        Assert.Contains(DiagnosticCodes.RetryOutsideCatch, Codes(C + body));

    [Fact]
    public void Retry_InNestedBlocksOfCatch_IsAllowed()
    {
        var src = C + """
            try {
                hr[0] = 1
            } catch {
                delay 1s
                if hr[1] == 0 {
                    retry
                }
                repeat 2 {
                    hr[2] = 1
                    retry
                }
            }
            """;
        Assert.Empty(Analyze(src));
    }

    [Fact]
    public void MS1111_RetryInFinally_TryIsAllowed()
    {
        var src = C + "log \"a\"\nfinally {\n    try {\n        coil[0] = OFF\n    } catch {\n        delay 100ms\n        retry\n    }\n}";
        var d = Assert.Single(Analyze(src));
        Assert.Equal((DiagnosticCodes.InvalidInFinally, 8), (d.Code, d.Span.StartLine));
        Assert.Empty(Analyze(C + "log \"a\"\nfinally {\n    try {\n        coil[0] = OFF\n    } catch {\n        log \"x\"\n    }\n}"));
    }

    [Theory]
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    retry\n}", true)]                                     // retry 沒有 delay
    [InlineData("loop {\n    try {\n        hr[0] = 1\n    } catch {\n        log \"x\"\n    }\n}", true)]   // 在迴圈內
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    delay 1s\n    retry\n}", false)]
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    if hr[1] == 0 {\n        wait hr[1] == 1 timeout 1s\n    }\n    retry\n}", false)]
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    log \"x\"\n}", false)]                                // 不重試
    public void MS2004_RetryWithoutDelay(string body, bool warns)
    {
        var d = Analyze(C + body).Where(x => x.Code == DiagnosticCodes.RetryWithoutDelay).ToList();
        Assert.Equal(warns ? 1 : 0, d.Count);
        if (warns) Assert.Equal(Severity.Warning, d[0].Severity);
    }

    [Fact]
    public void MS2004_RetryOfNestedTryBelongsToNestedTry()
    {
        // 外層 catch 本身沒有 retry（內層 catch 的 retry 屬於內層 try），外層不在迴圈內 → 外層不警告；內層有 delay
        var src = C + """
            try {
                hr[0] = 1
            } catch {
                try {
                    hr[1] = 1
                } catch {
                    delay 1s
                    retry
                }
            }
            """;
        Assert.Empty(Analyze(src));
    }

    [Fact]
    public void ConnectInsideTry_SatisfiesMS1108()
    {
        var src = "try {\n    connect tcp \"h\"\n    hr[0] = 1\n} catch {\n    log \"x\"\n}\nfinally {\n    coil[0] = OFF\n}";
        Assert.Empty(Analyze(src));
    }

    [Fact]
    public void MS2002_TryCountsAsBlocking()
    {
        Assert.Empty(Analyze(C + "loop {\n    try {\n        hr[0] = 1\n    } catch {\n        delay 1s\n    }\n}"));
        Assert.Contains(DiagnosticCodes.LoopWithoutBlocking,
            Codes(C + "loop {\n    try {\n        log \"a\"\n    } catch {\n        log \"b\"\n    }\n}"));
    }

    [Fact]
    public void Break_InsideTryAndCatch_UsesEnclosingLoop()
    {
        Assert.Empty(Analyze(C + "loop {\n    try {\n        hr[0] = 1\n        break\n    } catch {\n        delay 1s\n        break\n    }\n}"));
        Assert.Contains(DiagnosticCodes.BreakOutsideLoop, Codes(C + "try {\n    hr[0] = 1\n} catch {\n    break\n}"));
    }

    // ───────────── 格式化 ─────────────

    [Fact]
    public void Format_TryCatch()
    {
        var src = C + "try{\nhr[0]=1\n}catch comm,check{\ndelay 1s\nretry\n}catch{\nlog \"x\"\n}\n";
        var r = ScriptFormatter.Format(src);
        Assert.True(r.Succeeded);
        Assert.Equal(C + """
            try {
                hr[0] = 1
            } catch comm, check {
                delay 1s
                retry
            } catch {
                log "x"
            }

            """.Replace("\r\n", "\n"), r.Text);
        Assert.Equal(FormatterTests.Shape(ScriptParser.Parse(src).Script), FormatterTests.Shape(ScriptParser.Parse(r.Text!).Script));
    }
}
