using ModScript.Cli;
using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using NModbus.IO;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>try / catch / retry 的執行期語意（D-044）。</summary>
public class TryCatchTests
{
    // ───────────── 攔截與分流 ─────────────

    [Fact]
    public async Task CaughtError_RunsCatch_ThenContinuesAfterTry()
    {
        var o = await Run(Connect + """
            try {
                expect hr[0] == 1
                log "不會執行"
            } catch check {
                log "{error_kind} {error_code} {error_line} {error_message}"
            }
            log "after"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "check MS3002 3 expect 條件不成立", "after" }, o.Logs);

        var caught = Assert.Single(o.Events.OfType<ErrorCaught>());
        Assert.Equal((5, ErrorKind.Check, RuntimeCodes.ExpectFailed), (caught.CatchSpan.StartLine, caught.Kind, caught.Error.Code));
        // 失敗的那一行照常標成 Failed，之後才是 ErrorCaught
        var names = o.Events.Select(Describe).ToList();
        Assert.True(names.IndexOf("Exit L3 Failed") < names.IndexOf("ErrorCaught"));
        Assert.Contains("Exit L2 Ok", names);   // try 陳述句本身正常結束
    }

    [Fact]
    public async Task UnmatchedKind_Propagates()
    {
        var o = await Run(Connect + "try {\n    fail \"x\"\n} catch comm {\n    log \"no\"\n}\nlog \"no\"");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal((RuntimeCodes.Fail, "x"), (o.Result.Error!.Code, o.Result.Error.Message));
        Assert.Empty(o.Logs);
        Assert.Empty(o.Events.OfType<ErrorCaught>());
    }

    [Fact]
    public async Task FirstMatchingClause_ThenCatchAllTakesTheRest()
    {
        var src = Connect + """
            try {
                hr[0] = 1
            } catch comm {
                log "comm"
            } catch modbus {
                log "modbus {error_code}"
            } catch {
                log "rest {error_kind}"
            }
            try {
                let a = ON + 1
            } catch comm, modbus {
                log "no"
            } catch {
                log "rest {error_kind} {error_code}"
            }
            """;
        var fake = new FakeTransport();
        fake.InjectException(ModbusFunctionCodes.WriteSingleRegister, 0, 2);
        var o = await Run(src, fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "modbus MS3101", "rest script MS3201" }, o.Logs);
    }

    [Fact]
    public async Task ErrorInCatch_PropagatesOutward_NotToSiblingClause()
    {
        var o = await Run(Connect + """
            try {
                fail "a"
            } catch fail {
                fail "b"
            } catch {
                log "no"
            }
            finally {
                hr[9] = 1
            }
            """);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("b", o.Result.Error!.Message);
        Assert.Empty(o.Logs);
        Assert.Equal(1, o.Fake.HoldingRegisters[9]);
    }

    [Fact]
    public async Task NestedTry_UnmatchedInnerGoesToOuter()
    {
        var o = await Run(Connect + """
            try {
                try {
                    fail "x"
                } catch comm {
                    log "inner"
                }
            } catch fail {
                log "outer {error_message}"
            }
            """);
        Assert.Equal(new[] { "outer x" }, o.Logs);
    }

    [Fact]
    public async Task StringEquality_AndOtherStringOpsStillFail()
    {
        var ok = await Run(Connect + "let a = \"x\"\nexpect a == \"x\"\nexpect a != \"y\"\nexpect not (a == \"y\")");
        Assert.Equal(FinishStatus.Completed, ok.Result.Status);
        var bad = await Run(Connect + "let a = \"x\"\nexpect a < \"y\"");
        Assert.Equal(RuntimeCodes.TypeError, bad.Result.Error!.Code);
    }

    // ───────────── retry ─────────────

    [Fact]
    public async Task Retry_RerunsTryBody_OuterVariablesKept()
    {
        var o = await Run(Connect + """
            let n = 0
            try {
                let n = n + 1
                hr[0] = n
                if n < 3 {
                    fail "n = {n}"
                }
            } catch fail {
                log "{error_message}"
                delay 1ms
                retry
            }
            log "done {n}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "n = 1", "n = 2", "done 3" }, o.Logs);
        Assert.Equal(new[] { 1, 2 }, o.Events.OfType<TryRetried>().Select(r => r.Attempt));
        Assert.All(o.Events.OfType<TryRetried>(), r => Assert.Equal(3, r.TrySpan.StartLine));
        Assert.Equal(3, o.Fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task Retry_GiveUpWithFail_RunsFinally()
    {
        var o = await Run(Connect + """
            let failures = 0
            try {
                fail "x"
            } catch {
                let failures = failures + 1
                if failures >= 3 {
                    fail "放棄（{failures} 次）"
                }
                delay 1ms
                retry
            }
            finally {
                hr[1] = failures
            }
            """);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("放棄（3 次）", o.Result.Error!.Message);
        Assert.Equal(3, o.Fake.HoldingRegisters[1]);
        Assert.Equal(2, o.Events.OfType<TryRetried>().Count());
    }

    [Fact]
    public async Task Retry_FromLoopInsideCatch_LeavesTheLoop()
    {
        var o = await Run(Connect + """
            let n = 0
            try {
                let n = n + 1
                expect n >= 2
            } catch {
                loop {
                    delay 1ms
                    retry
                }
            }
            log "{n}"
            """);
        Assert.Equal(new[] { "2" }, o.Logs);
    }

    [Fact]
    public async Task Break_PassesThroughTryAndCatch()
    {
        var o = await Run(Connect + """
            let n = 0
            loop {
                let n = n + 1
                try {
                    expect n < 3
                    hr[n] = 1
                } catch {
                    break
                }
            }
            repeat 5 as i {
                try {
                    hr[10 + i] = 1
                    if i == 1 {
                        break
                    }
                } catch {
                    log "no"
                }
            }
            log "{n}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "3" }, o.Logs);
        Assert.Equal(new ushort[] { 1, 1, 0 }, o.Fake.HoldingRegisters[10..13]);
    }

    // ───────────── 連線狀態 ─────────────

    [Fact]
    public async Task Disconnect_ClosesConnection_LaterAccessIsNotConnected()
    {
        var fake = new FakeTransport { SimulateDisconnect = true };
        var o = await Run(Connect + """
            try {
                hr[0] = 1
            } catch comm {
                log "{error_code}"
            }
            try {
                hr[0] = 2
            } catch comm {
                log "{error_code}"
            }
            """, fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "MS3103", "MS3104" }, o.Logs);
        Assert.Single(fake.Calls);          // 第二次沒有送出
        Assert.True(fake.IsDisposed);
    }

    [Fact]
    public async Task Reconnect_WithRetry_AfterDisconnect()
    {
        var fake = new FakeTransport { SimulateDisconnect = true };
        fake.BeforeConnect = n => fake.SimulateDisconnect = n < 3;
        var o = await Run("""
            try {
                connect tcp "127.0.0.1" timeout 1s
                hr[0] = 7
            } catch comm {
                delay 1ms
                retry
            }
            log "ok"
            """, fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(3, fake.ConnectCount);
        Assert.Equal(7, fake.HoldingRegisters[0]);
        Assert.Equal(2, o.Events.OfType<TryRetried>().Count());
    }

    [Fact]
    public async Task ConnectFailure_IsCaughtAsComm()
    {
        var fake = new FakeTransport();
        fake.BeforeConnect = n => fake.ConnectFailure = n == 1 ? new IOException("連線被拒") : null;
        var o = await Run("""
            try {
                connect tcp "127.0.0.1"
                hr[0] = 1
            } catch comm {
                log "{error_code}"
                delay 1ms
                retry
            }
            """, fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "MS3103" }, o.Logs);
        Assert.Equal(1, fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task Timeout_IsComm_ConnectionKept()
    {
        var fake = new FakeTransport();
        int calls = 0;
        fake.BeforeRequest = _ => fake.SimulateTimeout = calls++ == 0;
        var o = await Run(Connect + "try {\n    hr[0] = 1\n} catch comm {\n    log \"{error_code}\"\n}\nhr[0] = 2", fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "MS3102" }, o.Logs);
        Assert.Equal(2, fake.HoldingRegisters[0]);
        Assert.Equal(1, fake.ConnectCount);
    }

    // ───────────── Stop 與 finally ─────────────

    [Fact]
    public async Task Stop_DuringCatchDelay_StopsAndRunsFinally()
    {
        var fake = new FakeTransport();
        var control = new ExecutionControl();
        var interp = Create(Compile(Connect + """
            try {
                fail "x"
            } catch {
                hr[2] = 1
                delay 1h
                retry
            }
            finally {
                hr[1] = 9
            }
            """), fake, control);
        var run = interp.RunAsync();
        await WaitUntil(() => fake.HoldingRegisters[2] == 1);
        control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FinishStatus.Stopped, result.Status);
        Assert.Equal(9, fake.HoldingRegisters[1]);
    }

    [Fact]
    public async Task FinallyTimeout_CannotBeCaught()
    {
        var o = await Run(Connect + "log \"a\"\nfinally {\n    try {\n        delay 5s\n    } catch {\n        log \"caught\"\n    }\n}",
            options: new InterpreterOptions { FinallyTimeout = TimeSpan.FromMilliseconds(100) });
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(FinallyStatus.TimedOut, o.Result.Finally!.Status);
        Assert.Equal(new[] { "a" }, o.Logs);
    }

    [Fact]
    public void KindOf_CoversEveryRuntimeCode()
    {
        var codes = typeof(RuntimeCodes).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        foreach (var code in codes)
        {
            var kind = RuntimeCodes.KindOf(code);
            if (code == RuntimeCodes.FinallyTimeout) Assert.Null(kind);
            else Assert.True(kind is not null, $"{code} 沒有對應的 catch 類別");
        }
    }

    // ───────────── NModbus：逾時後清空接收緩衝區 ─────────────

    [Fact]
    public async Task NModbus_AfterTimeout_DiscardsLateResponse()
    {
        var stream = new LateResponseStream();
        var factory = new DelegateTransportFactory(_ => new NModbusTransport((_, _) => Task.FromResult<IStreamResource>(stream)));
        var interp = new Interpreter(Compile("""
            connect tcp "127.0.0.1" timeout 200ms
            try {
                log "{hr[0]}"
            } catch comm {
                log "{error_code}"
            }
            log "{hr[0]}"
            """), factory);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Status == FinishStatus.Completed, result.Error?.ToString());
        Assert.Equal(new[] { "MS3102", "4660" }, interp.Events.Drain().OfType<LogEmitted>().Select(l => l.Message));
        Assert.True(stream.Discards >= 1);
    }

    /// <summary>
    /// Modbus TCP 的假串流：第一筆請求逾時，逾時之後它的回應（值 0xDEAD）才「遲到」進緩衝區；
    /// 之後的請求正常回應 0x1234。沒有清空緩衝區時，第二筆會讀到遲到的回應（transaction id 不符）。
    /// </summary>
    private sealed class LateResponseStream : IStreamResource
    {
        private readonly Queue<byte> _inbox = new();
        private byte[]? _late;
        private int _requests;
        public int Discards { get; private set; }

        public int InfiniteTimeout => Timeout.Infinite;
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }

        public void DiscardInBuffer()
        {
            Discards++;
            _inbox.Clear();
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            var tid = (ushort)(buffer[offset] << 8 | buffer[offset + 1]);
            var unit = buffer[offset + 6];
            if (++_requests == 1)
            {
                _late = ModbusFrames.TcpAdu(tid, unit, ModbusFrames.ReadRegistersResponse(3, [0xDEAD]));
                return;
            }
            foreach (var b in ModbusFrames.TcpAdu(tid, unit, ModbusFrames.ReadRegistersResponse(3, [0x1234]))) _inbox.Enqueue(b);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            if (_late is { } late)
            {
                _late = null;
                foreach (var b in late) _inbox.Enqueue(b);
                throw new TimeoutException("模擬逾時");
            }
            if (_inbox.Count == 0) throw new IOException("沒有資料");
            int n = 0;
            while (n < count && _inbox.Count > 0) buffer[offset + n++] = _inbox.Dequeue();
            return n;
        }

        public void Dispose() { }
    }
}

public class TryCatchCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modscript-tests-" + Guid.NewGuid().ToString("N"));

    public TryCatchCliTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private async Task<(int code, string stdout, string stderr)> RunCli(string src, params string[] extra)
    {
        var path = Path.Combine(_dir, "t.mbs");
        File.WriteAllText(path, src);
        var o = new StringWriter();
        var e = new StringWriter();
        var fake = new FakeTransport();
        var app = new CliApp(o, e) { TransportFactory = new DelegateTransportFactory(_ => fake) };
        var code = await app.RunAsync(["run", path, .. extra]).WaitAsync(TimeSpan.FromSeconds(30));
        return (code, o.ToString().Replace("\r\n", "\n"), e.ToString().Replace("\r\n", "\n"));
    }

    private const string Script = """
        connect tcp "h"
        let n = 0
        try {
            let n = n + 1
            expect n >= 2 else fail "第 {n} 次"
        } catch check {
            delay 1ms
            retry
        }
        log "done"
        """;

    [Fact]
    public async Task CaughtError_IsWarningOnStderr_ExitCodeUnaffected()
    {
        var (code, stdout, stderr) = await RunCli(Script);
        Assert.Equal(0, code);
        Assert.Equal("done\n", stdout);
        // expect … else fail 失敗時是 MS3002（check 類別），只是訊息換成自己寫的
        Assert.Contains("t.mbs(5,5): warning MS3002: 第 1 次（已被第 6 行的 catch 攔截，類別 check）", stderr);
        Assert.Contains("完成", stderr);
    }

    [Fact]
    public async Task Trace_ShowsCatchAndRetry()
    {
        var (code, stdout, _) = await RunCli(Script, "--trace");
        Assert.Equal(0, code);
        var lines = CliTests.Normalize(stdout).Split('\n');
        var catchHeader = Array.FindIndex(lines, l => l == "[t] L6   } catch check {");
        Assert.True(catchHeader > 0, stdout);
        Assert.Equal("            CATCH check MS3002 第 1 次", lines[catchHeader + 1]);
        Assert.Contains("[t] L3   try {", lines);
        Assert.Contains("            RETRY #1", lines);
    }
}
