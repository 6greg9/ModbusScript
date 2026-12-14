using ModScript.Cli;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>副程式（D-051）的執行期語意、執行控制與 CLI 輸出。</summary>
public class SubroutineTests
{
    private const string Two = "connect tcp \"10.0.0.1\" as plc\nconnect rtu \"COM3\" baud 19200 unit 3 as meter\n";

    private static async Task<(ScriptResult Result, List<ExecEvent> Events, SimulatedNetwork Net)> RunSim(string src)
    {
        var net = new SimulatedNetwork();
        var interp = new Interpreter(Compile(src), net);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return (result, interp.Events.Drain(), net);
    }

    private static IEnumerable<string> Logs(List<ExecEvent> events) => events.OfType<LogEmitted>().Select(l => l.Message);

    // ───────────── 呼叫與 return ─────────────

    [Fact]
    public async Task Call_And_Return_Value()
    {
        var o = await Run(Connect + """
            sub add(a, b) {
                return a + b
            }
            sub greet(name) {
                log "hi {name}"
            }
            let x = add(2, 3)
            greet("pump")
            log "x = {x}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["hi pump", "x = 5"], o.Logs);
    }

    [Fact]
    public async Task SubDeclaration_IsSkipped_AndCanBeCalledBeforeDefinition()
    {
        var o = await Run(Connect + "f(7)\nsub f(v) {\n    hr[0] = v\n}\nlog \"{hr[0]}\"\n");
        Assert.Equal(["7"], o.Logs);
        Assert.DoesNotContain(o.Events.OfType<LineEntered>(), l => l.Span.StartLine == 3);   // sub 那一行不執行
    }

    [Fact]
    public async Task Arguments_AreCopied_CallerVariablesUnchanged()
    {
        var o = await Run(Connect + """
            sub bump(x) {
                let x = x + 1
                let i = 99
                return x
            }
            let x = 1
            let i = 0
            let y = bump(x)
            log "{x} {y} {i}"
            """);
        Assert.Equal(["1 2 0"], o.Logs);
    }

    [Fact]
    public async Task Return_ExitsFromLoopsAndTry()
    {
        var o = await Run(Connect + """
            sub find(target) {
                repeat 10 as i {
                    try {
                        if hr[i] == target {
                            return i
                        }
                    } catch {
                        log "不會執行"
                    }
                }
                return -1
            }
            hr[0..3] = [5, 6, 7, 8]
            let a = find(7)
            let b = find(1)
            log "{a} {b}"
            """);
        Assert.Equal(["2 -1"], o.Logs);
    }

    [Fact]
    public async Task BareReturn_EndsSubEarly()
    {
        var o = await Run(Connect + "sub f(x) {\n    if x > 0 {\n        return\n    }\n    log \"zero\"\n}\nf(1)\nf(0)\n");
        Assert.Equal(["zero"], o.Logs);
    }

    [Fact]
    public async Task MS3208_ValueSubEndsWithoutReturn()
    {
        var o = await Run(Connect + "sub f() {\n    if hr[0] > 0 {\n        return 1\n    }\n}\nlet x = f()\nlog \"{x}\"\n");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(RuntimeCodes.MissingReturnValue, o.Result.Error!.Code);
        Assert.Equal(7, o.Result.Error.Span.StartLine);                      // 指向呼叫那一行
        Assert.Equal(Language.Ast.ErrorKind.Script, RuntimeCodes.KindOf(RuntimeCodes.MissingReturnValue));
    }

    [Fact]
    public async Task ValueSub_CalledAsStatement_DiscardsValue()
    {
        var o = await Run(Connect + "sub f() {\n    hr[1] = 4\n    return hr[1]\n}\nf()\nlog \"{hr[1]}\"\n");
        Assert.Equal(["4"], o.Logs);
    }

    [Fact]
    public async Task Arguments_ShareOneReadCache()
    {
        var o = await Run(Connect + "sub add(a, b) {\n    return a + b\n}\nlet x = add(hr[0], hr[0])\nlog \"{x}\"\n");
        Assert.Single(o.Fake.CallsFor(3));
    }

    // ───────────── 裝置參數 ─────────────

    [Fact]
    public async Task DeviceParams_AreBoundAtCall()
    {
        var o = await RunSim(Two + """
            sub copy(src, dst, n) {
                repeat n as i {
                    dst.hr[10 + i] = src.hr[i]
                }
            }
            sub forward(d) {
                copy(meter, d, 2)
            }
            meter.hr[0..1] = [11, 22]
            forward(plc)
            log "{plc.hr[10]} {plc.hr[11]} {meter.hr[10]}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["11 22 0"], Logs(o.Events));
        Assert.Equal(11, o.Net.MemoryOf("plc")!.HoldingRegisters[10]);
        var devices = o.Events.OfType<FrameSent>().Select(f => f.Device).ToList();
        Assert.DoesNotContain("dst", devices);
        Assert.DoesNotContain("src", devices);
        Assert.Contains("plc", devices);
    }

    [Fact]
    public async Task DeviceParam_ErrorDevice_IsRealDeviceName()
    {
        // meter（RTU）沒有回應
        var factory = new DelegateTransportFactory(o => new FakeTransport { SimulateTimeout = o.Kind == ConnectionKind.Rtu });
        var src = Two + """
            sub poke(d) {
                d.hr[0] = 1
            }
            try {
                poke(meter)
            } catch comm {
                log "{error_device} {error_line}"
            }
            """;
        var interp = new Interpreter(Compile(src), factory);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(FinishStatus.Completed, result.Status);
        Assert.Equal(["meter 4"], Logs(interp.Events.Drain()));            // error_line 是副程式內的那一行
    }

    // ───────────── 錯誤與呼叫路徑 ─────────────

    [Fact]
    public async Task Error_InNestedSub_CarriesCallStack()
    {
        var o = await Run(Connect + """
            sub inner(x) {
                expect x > 5 else fail "太小"
            }
            sub outer(x) {
                inner(x)
            }
            outer(1)
            """);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        var e = o.Result.Error!;
        Assert.Equal((RuntimeCodes.ExpectFailed, 3), (e.Code, e.Span.StartLine));
        Assert.Equal([("outer", 8), ("inner", 6)], e.CallStack.Select(f => (f.Name, f.CallSite.StartLine)));
        // 呼叫那幾行也標成失敗
        var failed = o.Events.OfType<LineExited>().Where(x => x.Result == LineResult.Failed).Select(x => x.Span.StartLine).ToList();
        Assert.Equal([3, 6, 8], failed);
    }

    [Fact]
    public async Task Error_InMain_HasNoCallStack()
    {
        var o = await Run(Connect + "sub f() {\n    hr[0] = 1\n}\nf()\nfail \"x\"\n");
        Assert.Empty(o.Result.Error!.CallStack);
    }

    [Fact]
    public async Task Error_InSub_CaughtByCaller_ThenRetryCallsAgain()
    {
        var o = await Run(Connect + """
            sub check() {
                hr[0] = hr[0] + 1
                expect hr[0] >= 3
            }
            try {
                check()
            } catch check {
                log "第 {hr[0]} 次失敗，L{error_line}"
                delay 1ms
                retry
            }
            log "完成 {hr[0]}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["第 1 次失敗，L4", "第 2 次失敗，L4", "完成 3"], o.Logs);
    }

    [Fact]
    public async Task Finally_CanCallSub()
    {
        var o = await Run(Connect + "sub safe() {\n    coil[0] = OFF\n    log \"safe\"\n}\ncoil[0] = ON\nfail \"x\"\nfinally {\n    safe()\n}\n");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(FinallyStatus.Completed, o.Result.Finally!.Status);
        Assert.Equal(["safe"], o.Logs);
        Assert.False(o.Fake.Coils[0]);
    }

    // ───────────── 事件 ─────────────

    [Fact]
    public async Task LineEntered_CallStack_And_PerFrameLoopIterations()
    {
        var o = await Run(Connect + """
            sub f(k) {
                repeat 2 as j {
                    hr[k * 10 + j] = j
                }
            }
            repeat 2 as i {
                f(i)
            }
            """);
        var entered = o.Events.OfType<LineEntered>().ToList();
        var call = entered.Where(l => l.Span.StartLine == 8).ToList();
        Assert.Equal(2, call.Count);
        Assert.All(call, l => Assert.Null(l.CallStack));
        Assert.Equal([[0], [1]], call.Select(l => l.LoopIterations.ToArray()));

        var body = entered.Where(l => l.Span.StartLine == 4).ToList();
        Assert.Equal(4, body.Count);
        Assert.All(body, l => Assert.Equal(("f", 8), (l.CallStack!.Single().Name, l.CallStack!.Single().CallSite.StartLine)));
        Assert.Equal([[0], [1], [0], [1]], body.Select(l => l.LoopIterations.ToArray()));   // 只有本體自己的迴圈
    }

    // ───────────── Step Over / Into / Out ─────────────

    private const string StepScript = """
        sub f() {
            log "a"
            log "b"
        }
        f()
        log "c"
        f()
        """;

    private static async Task<List<int>> PausedLines(string src, Action<Paused, ExecutionControl> onPause, int[]? breakpoints = null)
    {
        var control = new ExecutionControl(startPaused: true);
        foreach (var b in breakpoints ?? []) control.SetBreakpoint(b);
        var interp = Create(ParseOnly(src), new FakeTransport(), control);
        var run = interp.RunAsync();
        var lines = new List<int>();
        await foreach (var e in interp.Events.ReadAllAsync().WithCancellation(new CancellationTokenSource(10_000).Token))
        {
            if (e is not Paused p) continue;
            lines.Add(p.Span.StartLine);
            onPause(p, control);
        }
        Assert.Equal(FinishStatus.Completed, (await run).Status);
        return lines;
    }

    [Fact]
    public async Task StepInto_EntersSub() =>
        Assert.Equal([5, 2, 3, 6, 7, 2, 3], await PausedLines(StepScript, (_, c) => c.Step()));

    [Fact]
    public async Task StepOver_SkipsSubBody() =>
        Assert.Equal([5, 6, 7], await PausedLines(StepScript, (_, c) => c.StepOver()));

    [Fact]
    public async Task StepOver_StopsAtBreakpointInsideSub() =>
        Assert.Equal([5, 3, 6, 7, 3], await PausedLines(StepScript, (_, c) => c.StepOver(), breakpoints: [3]));

    [Fact]
    public async Task StepOut_ReturnsToCaller()
    {
        // 進入第一個 f，停在 L2 後跳出 → 停在 L6；之後 Step Out 在主程式等同 Run
        int n = 0;
        var lines = await PausedLines(StepScript, (_, c) =>
        {
            switch (n++)
            {
                case 0: c.Step(); break;        // L5 → 進入
                case 1: c.StepOut(); break;     // L2 → 跳出
                default: c.StepOut(); break;    // L6 → 主程式：Run
            }
        });
        Assert.Equal([5, 2, 6], lines);
    }

    [Fact]
    public async Task StepOver_WithinSub_StaysInSub()
    {
        // L5 進入 → L2；之後 Step Over：L3、回到主程式 L6、L7（跳過第二次呼叫的本體）
        int n = 0;
        Assert.Equal([5, 2, 3, 6, 7], await PausedLines(StepScript, (_, c) =>
        {
            if (n++ == 0) c.Step();
            else c.StepOver();
        }));
    }

    [Fact]
    public async Task Paused_CarriesCallStack()
    {
        var stacks = new List<int>();
        await PausedLines(StepScript, (p, c) =>
        {
            stacks.Add(p.CallStack?.Count ?? 0);
            c.Step();
        });
        Assert.Equal([0, 1, 1, 0, 0, 1, 1], stacks);
    }

    // ───────────── CLI ─────────────

    private static async Task<(int Code, string Stdout, string Stderr)> Cli(string src, params string[] extra)
    {
        var path = Path.Combine(Path.GetTempPath(), $"modscript-sub-{Guid.NewGuid():N}.mbs");
        File.WriteAllText(path, src);
        try
        {
            var o = new StringWriter();
            var e = new StringWriter();
            var fake = new FakeTransport();
            var app = new CliApp(o, e) { TransportFactory = new DelegateTransportFactory(_ => fake) };
            var code = await app.RunAsync(["run", path, .. extra]).WaitAsync(TimeSpan.FromSeconds(30));
            return (code, o.ToString().Replace("\r\n", "\n"), e.ToString().Replace("\r\n", "\n"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Cli_Trace_IndentsByCallDepth()
    {
        var (code, stdout, _) = await Cli(Connect + "sub inner() {\n    hr[0] = 1\n}\nsub outer() {\n    inner()\n}\nouter()\n", "--trace");
        Assert.Equal(0, code);
        var lines = stdout.Split('\n').Where(l => l.StartsWith('[')).Select(l => l[(l.IndexOf(']') + 2)..]).ToList();
        Assert.Equal(["L1   connect tcp \"127.0.0.1\"", "L8   outer()", "L6     inner()", "L3       hr[0] = 1"], lines);
    }

    [Fact]
    public async Task Cli_Error_PrintsCallPath()
    {
        var (code, _, stderr) = await Cli(Connect + "sub f(x) {\n    expect x > 1 else fail \"太小\"\n}\nf(0)   // 呼叫\n");
        Assert.Equal(1, code);
        Assert.Contains("error MS3002: 太小", stderr);
        Assert.Contains("    呼叫路徑：第 5 行 f(0)", stderr);
    }

    [Fact]
    public void LogFormatter_AppendsCallPath()
    {
        var d = new Diagnostic(Severity.Error, RuntimeCodes.Fail, "x", new SourceSpan(3, 1, 3, 5))
        {
            CallStack = [new CallFrame("f", new SourceSpan(9, 1, 9, 4))],
        };
        Assert.Equal("（呼叫路徑：第 9 行 f）", Logging.RunLogFormatter.CallPathSuffix(d));
        Assert.Equal("", Logging.RunLogFormatter.CallPathSuffix(d with { CallStack = Array.Empty<CallFrame>() }));
    }

    [Fact]
    public void Diagnostic_DefaultCallStack_DoesNotBreakEquality() =>
        Assert.Equal(new Diagnostic(Severity.Error, "MS3001", "x", SourceSpan.None), new Diagnostic(Severity.Error, "MS3001", "x", SourceSpan.None));
}
