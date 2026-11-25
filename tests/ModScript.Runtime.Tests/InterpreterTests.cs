using System.Diagnostics;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;
using FC = ModScript.Runtime.Transport.ModbusFunctionCodes;

namespace ModScript.Runtime.Tests;

public class InterpreterTests
{
    // ───────────── 寫入 ─────────────

    [Fact]
    public async Task Write_AllSpacesAndTypes()
    {
        var o = await Run(Connect + """
            coil[0] = ON
            coil[1] = 1
            coil[10..13] = [ON, OFF, 1, 0]
            hr[100] = 1234
            hr[101]:i16 = -2
            hr[200]:u32 = 0x11223344
            hr[202]:i32 = -2
            hr[204]:f32 = 3.14
            hr[210]:f64 = 1.5
            hr[300..303] = [1, 2, 3, 4]
            hr[400..403]:f32 = [1.5, -2]
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        var f = o.Fake;
        Assert.True(f.Coils[0]);
        Assert.True(f.Coils[1]);
        Assert.Equal(new[] { true, false, true, false }, f.Coils[10..14]);
        Assert.Equal(1234, f.HoldingRegisters[100]);
        Assert.Equal(0xFFFE, f.HoldingRegisters[101]);
        Assert.Equal(new ushort[] { 0x1122, 0x3344 }, f.HoldingRegisters[200..202]);
        Assert.Equal(new ushort[] { 0xFFFF, 0xFFFE }, f.HoldingRegisters[202..204]);
        Assert.Equal(new ushort[] { 0x4048, 0xF5C3 }, f.HoldingRegisters[204..206]);
        Assert.Equal(new ushort[] { 0x3FF8, 0, 0, 0 }, f.HoldingRegisters[210..214]);
        Assert.Equal(new ushort[] { 1, 2, 3, 4 }, f.HoldingRegisters[300..304]);
        Assert.Equal(new ushort[] { 0x3FC0, 0, 0xC000, 0 }, f.HoldingRegisters[400..404]);

        Assert.Equal(new byte[] { FC.WriteSingleCoil, FC.WriteSingleCoil, FC.WriteMultipleCoils, FC.WriteSingleRegister, FC.WriteSingleRegister,
            FC.WriteMultipleRegisters, FC.WriteMultipleRegisters, FC.WriteMultipleRegisters, FC.WriteMultipleRegisters,
            FC.WriteMultipleRegisters, FC.WriteMultipleRegisters }, f.Calls.Select(c => c.FunctionCode));
    }

    [Theory]
    [InlineData("ABCD", 0x1122, 0x3344)]
    [InlineData("CDAB", 0x3344, 0x1122)]
    [InlineData("BADC", 0x2211, 0x4433)]
    [InlineData("DCBA", 0x4433, 0x2211)]
    public async Task ByteOrder_WriteAndReadBack(string order, int w0, int w1)
    {
        var o = await Run(Connect + $"option byteorder = {order}\nhr[0]:u32 = 0x11223344\nlog \"{{hr[0]:u32}} {{hr[0]:i32}}\"");
        Assert.Equal(new[] { (ushort)w0, (ushort)w1 }, o.Fake.HoldingRegisters[0..2]);
        Assert.Equal("287454020 287454020", Assert.Single(o.Logs));
    }

    [Fact]
    public async Task Read_AllSpacesAndTypes()
    {
        var f = new FakeTransport();
        f.Coils[3] = true;
        f.DiscreteInputs[5] = true;
        f.InputRegisters[10] = 0xFFFF; f.InputRegisters[11] = 0xFFFE;   // i32 -2
        f.HoldingRegisters[0] = 0x4048; f.HoldingRegisters[1] = 0xF5C3; // f32 3.14
        f.HoldingRegisters[5] = 0b1000;
        f.HoldingRegisters[20] = 0x8000;
        var o = await Run(Connect + """
            log "{coil[3]} {di[5]} {di[4]} {ir[10]:i32} {hr[0]:f32} {hr[5].3} {hr[5].2}"
            log "{hr[20]} {hr[20]:i16} {coil[2..4]} {ir[10..11]} {hr[0..1]:f32}"
            """, f);
        Assert.Equal(new[] { "ON ON OFF -2 3.14 1 0", "32768 -32768 [OFF, ON, OFF] [65535, 65534] [3.14]" }, o.Logs);
    }

    [Fact]
    public async Task OneBasedAddressing()
    {
        var o = await Run(Connect + "option addressing = one_based\nhr[1] = 7\ncoil[1] = ON");
        Assert.Equal(7, o.Fake.HoldingRegisters[0]);
        Assert.True(o.Fake.Coils[0]);
        Assert.All(o.Fake.Calls, c => Assert.Equal(0, c.Start));
    }

    [Fact]
    public async Task WriteMode_Fc16()
    {
        var o = await Run(Connect + "option write_mode = fc16\nhr[1] = 7");
        Assert.Equal(FC.WriteMultipleRegisters, Assert.Single(o.Fake.Calls).FunctionCode);
    }

    [Fact]
    public async Task BitWrite_IsReadModifyWrite()
    {
        var f = new FakeTransport();
        f.HoldingRegisters[100] = 0b0001;
        var o = await Run(Connect + "hr[100].3 = ON\nhr[100].0 = 0", f);
        Assert.Equal(0b1000, f.HoldingRegisters[100]);
        Assert.Equal(new[] { FC.ReadHoldingRegisters, FC.WriteSingleRegister, FC.ReadHoldingRegisters, FC.WriteSingleRegister },
            f.Calls.Select(c => c.FunctionCode));
    }

    [Fact]
    public async Task Unit_SwitchesSlaveId()
    {
        var o = await Run("connect tcp \"h\" unit 3\nhr[0] = 1\nunit 9\nhr[0] = 2");
        Assert.Equal(new byte[] { 3, 9 }, o.Fake.Calls.Select(c => c.Unit));
        Assert.Equal(3, o.Fake.ConnectedWith!.Unit);
    }

    [Theory]
    [InlineData("hr[0] = 70000", "MS3202")]
    [InlineData("hr[0] = -1", "MS3202")]
    [InlineData("hr[0]:i16 = 40000", "MS3202")]
    [InlineData("hr[0] = 1.5", "MS3201")]
    [InlineData("coil[0] = 2", "MS3202")]
    [InlineData("hr[0..1] = [1]", "MS3202")]
    [InlineData("hr[0..1] = 5", "MS3201")]
    public async Task Write_OutOfRange_Fails_NoTruncation(string stmt, string code)
    {
        var o = await Run(Connect + stmt);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(code, o.Result.Error!.Code);
        Assert.Equal(2, o.Result.Error.Span.StartLine);
        Assert.DoesNotContain(o.Fake.Calls, c => c.FunctionCode >= 5);
    }

    // ───────────── 運算式與值 ─────────────

    [Fact]
    public async Task Expressions_AndFormatting()
    {
        var o = await Run("""
            let a = 7
            let b = 2
            let t = 500ms
            log "{a / b} {a % b} {a / 2.0} {-a} {~0 & 0xFF} {1 << 4} {a > b and b > 0} {not a == b}"
            log "{t * 2} {t + 1s} {2m} {[1, 2.5, ON]} {0.1 + 0.2} {ON == 1}"
            """);
        Assert.Equal(new[] { "3 1 3.5 -7 255 16 ON ON", "1s 1500ms 2m [1, 2.5, ON] 0.30000000000000004 ON" }, o.Logs);
    }

    [Fact]
    public async Task ShortCircuit_SkipsRead()
    {
        var o = await Run(Connect + "let x = false and hr[0] == 1\nlet y = true or hr[1] == 1\nlog \"{x}{y}\"");
        Assert.Empty(o.Fake.Calls);
    }

    [Theory]
    [InlineData("let a = 1 / 0", "MS3203")]
    [InlineData("let a = 9223372036854775807 + 1", "MS3203")]
    [InlineData("let a = 1s + 1", "MS3201")]
    [InlineData("let a = ON + 1", "MS3201")]
    public async Task RuntimeErrors_PointToLine(string stmt, string code)
    {
        var o = await Run($"log \"x\"\n{stmt}\nlog \"{{a}}\"");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(code, o.Result.Error!.Code);
        Assert.Equal(2, o.Result.Error.Span.StartLine);
    }

    [Fact]
    public async Task Scoping_LetReassignsOuter()
    {
        var o = await Run("let n = 0\nrepeat 3 {\n  let n = n + 1\n  let tmp = n\n  log \"{tmp}\"\n}\nlog \"{n}\"", analyze: false);
        Assert.Equal(new[] { "1", "2", "3", "3" }, o.Logs);
    }

    // ───────────── 讀取快取 ─────────────

    [Fact]
    public async Task SameAddress_ReadOncePerStatement()
    {
        var f = new FakeTransport();
        f.HoldingRegisters[0] = 5;
        var o = await Run(Connect + "let a = hr[0] + hr[0] * hr[0]\nlog \"{a} {hr[0]}\"", f);
        Assert.Equal("30 5", Assert.Single(o.Logs));
        Assert.Equal(2, f.Calls.Count);   // 每個陳述句各一次
    }

    [Fact]
    public async Task Cache_KeyIncludesType_AndUnit()
    {
        var f = new FakeTransport();
        var o = await Run(Connect + "let a = hr[0]:i16 + hr[0]:u16 + hr[0].1 + hr[0].2\nlog \"{a}\"", f);
        Assert.Equal(2, f.Calls.Count);   // i16、u16（bit 讀取與 u16 共用）
    }

    [Fact]
    public async Task Cache_SharedAcrossElseIfConditions()
    {
        var f = new FakeTransport();
        f.HoldingRegisters[0] = 3;
        var o = await Run(Connect + "if hr[0] == 1 {\n  log \"1\"\n} else if hr[0] == 3 {\n  log \"3\"\n}", f);
        Assert.Equal("3", Assert.Single(o.Logs));
        Assert.Single(f.Calls);
    }

    // ───────────── wait / while / repeat / break ─────────────

    [Fact]
    public async Task Wait_Succeeds_WhenConditionBecomesTrue()
    {
        var f = new FakeTransport();
        int reads = 0;
        f.BeforeRequest = c => { if (c.FunctionCode == FC.ReadHoldingRegisters && ++reads == 3) f.HoldingRegisters[100] = 0b1000; };
        var o = await Run(Connect + "wait hr[100].3 == 1 every 10ms timeout 2s", f);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        var waits = o.Events.OfType<LineWaiting>().ToList();
        Assert.Equal(3, waits.Count);
        Assert.Equal(new[] { "0", "0", "1" }, waits.Select(w => w.LastValue));
        Assert.Equal(3, f.Calls.Count);   // 每次輪詢都是新的讀取
    }

    [Fact]
    public async Task Wait_Timeout_FailsWithMessage()
    {
        var sw = Stopwatch.StartNew();
        var o = await Run(Connect + "log \"a\"\nwait hr[0] == 1 every 20ms timeout 150ms else fail \"start bit 沒起來\"");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("start bit 沒起來", o.Result.Error!.Message);
        Assert.Equal(3, o.Result.Error.Span.StartLine);
        Assert.InRange(sw.ElapsedMilliseconds, 140, 2000);
    }

    [Fact]
    public async Task Wait_Timeout_DefaultMessage()
    {
        var o = await Run(Connect + "wait coil[0] timeout 50ms");
        Assert.Equal("MS3003", o.Result.Error!.Code);
    }

    [Fact]
    public async Task Wait_UsesOptionWaitEvery()
    {
        var o = await Run(Connect + "option wait_every = 10ms\nwait hr[0] == 1 timeout 200ms");
        Assert.InRange(o.Events.OfType<LineWaiting>().Count(), 8, 25);
    }

    [Fact]
    public async Task Wait_SubMillisecondRemaining_DoesNotBusyPoll()
    {
        // 第一次輪詢後剩餘時間 < 1ms。Task.Delay(TimeSpan) 會把毫秒無條件捨去，
        // 舊版變成 Task.Delay(0) 立刻完成，在逾時前的最後不到 1ms 內連續輪詢數十到上百次。
        var o = await Run(Connect + "wait hr[0] == 1 every 10ms timeout 1ms");
        Assert.Equal("MS3003", o.Result.Error!.Code);
        Assert.InRange(o.Events.OfType<LineWaiting>().Count(), 1, 2);
    }

    [Fact]
    public async Task Wait_PollIntervalIsNeverShorterThanEvery()
    {
        var fake = new FakeTransport();
        var stamps = new List<long>();
        fake.BeforeRequest = c => { if (c.FunctionCode == FC.ReadHoldingRegisters) stamps.Add(Stopwatch.GetTimestamp()); };
        var o = await Run(Connect + "option wait_every = 10ms\nwait hr[0] == 1 timeout 300ms", fake);
        Assert.Equal("MS3003", o.Result.Error!.Code);
        // 最後一次間隔會縮短為剩餘時間（D-016），不檢查
        var gaps = stamps.Zip(stamps.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).SkipLast(1).ToList();
        Assert.NotEmpty(gaps);
        Assert.All(gaps, g => Assert.True(g >= 10, $"輪詢間隔 {g:F2}ms 短於 every 10ms；全部：{string.Join(", ", gaps.Select(x => x.ToString("F1")))}"));
    }

    [Fact]
    public async Task Delay_IsNeverShorterThanRequested()
    {
        var sw = Stopwatch.StartNew();
        var o = await Run(Connect + "repeat 10 {\n  delay 10ms\n}");
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(100), $"10 次 delay 10ms 只花了 {sw.Elapsed.TotalMilliseconds:F1}ms");
    }

    [Fact]
    public async Task While_Timeout_Fails()
    {
        var o = await Run(Connect + "while hr[0] == 0 timeout 100ms {\n  delay 10ms\n}");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("MS3004", o.Result.Error!.Code);
        Assert.Equal(2, o.Result.Error.Span.StartLine);
    }

    [Fact]
    public async Task While_EndsWhenConditionFalse()
    {
        var o = await Run(Connect + "while hr[0] < 3 {\n  hr[0] = hr[0] + 1\n}");
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(3, o.Fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task Repeat_AsIndex()
    {
        var o = await Run(Connect + "repeat 4 as i {\n  hr[400 + i] = i * 10\n}");
        Assert.Equal(new ushort[] { 0, 10, 20, 30, 0 }, o.Fake.HoldingRegisters[400..405]);
        var enters = o.Events.OfType<LineEntered>().Where(e => e.Span.StartLine == 3).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3 }, enters.Select(e => e.LoopIterations.Single()));
    }

    [Fact]
    public async Task Repeat_Zero_And_Negative()
    {
        var o = await Run(Connect + "repeat 0 {\n  hr[0] = 1\n}");
        Assert.Empty(o.Fake.Calls);
        var bad = await Run(Connect + "let n = -1\nrepeat n {\n  hr[0] = 1\n}");
        Assert.Equal("MS3202", bad.Result.Error!.Code);
    }

    [Fact]
    public async Task Break_ExitsInnermostLoop()
    {
        var f = new FakeTransport();
        f.InputRegisters[20] = 1000;
        var o = await Run(Connect + """
            repeat 3 as i {
                repeat 10 as j {
                    if ir[20] > 900 and j == 2 {
                        break
                    }
                    hr[i * 10 + j] = 1
                }
            }
            """, f);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(6, f.HoldingRegisters.Take(40).Count(v => v == 1));
    }

    [Fact]
    public async Task Loop_Break()
    {
        var o = await Run(Connect + "loop {\n  hr[0] = hr[0] + 1\n  if hr[0] >= 5 {\n    break\n  }\n}");
        Assert.Equal(5, o.Fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task Loop_MinimumIterationInterval()
    {
        var sw = Stopwatch.StartNew();
        var o = await Run("let n = 0\nrepeat 50 {\n  let n = n + 1\n}\nlog \"{n}\"", analyze: false);
        Assert.Equal("50", Assert.Single(o.Logs));
        Assert.True(sw.ElapsedMilliseconds >= 49, $"{sw.ElapsedMilliseconds}ms");
    }

    // ───────────── expect / fail ─────────────

    [Fact]
    public async Task Expect_Fails_WithMessage()
    {
        var o = await Run(Connect + "expect di[5] == ON else fail \"門沒關 {di[5]}\"");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("門沒關 OFF", o.Result.Error!.Message);
        Assert.Equal("MS3002", o.Result.Error.Code);
    }

    [Fact]
    public async Task Fail_Statement()
    {
        var o = await Run("log \"a\"\nfail \"boom\"\nlog \"b\"");
        Assert.Equal(("MS3001", "boom", 2), (o.Result.Error!.Code, o.Result.Error.Message, o.Result.Error.Span.StartLine));
        Assert.Equal(new[] { "a" }, o.Logs);
    }

    // ───────────── Modbus 錯誤 ─────────────

    [Fact]
    public async Task ModbusException_PointsToLine()
    {
        var f = new FakeTransport();
        f.InjectException(FC.ReadHoldingRegisters, 50, 2);
        var o = await Run(Connect + "hr[0] = 1\nlet a = hr[50]\nlog \"{a}\"", f);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        var d = Assert.IsType<ModbusDiagnostic>(o.Result.Error);
        Assert.Equal(("MS3101", 3, (byte)3, (byte?)2), (d.Code, d.Span.StartLine, d.FunctionCode, d.ExceptionCode));
        Assert.Contains("Illegal Data Address", d.Message);
        var rx = o.Events.OfType<FrameReceived>().Last();
        Assert.Equal(new byte[] { 0x83, 0x02 }, rx.Bytes[^2..]);
        Assert.Contains(o.Events.OfType<LineExited>(), e => e.Span.StartLine == 3 && e.Result == LineResult.Failed);
    }

    [Fact]
    public async Task ModbusTimeout()
    {
        var f = new FakeTransport { SimulateTimeout = true };
        var o = await Run(Connect + "hr[0] = 1", f);
        var d = Assert.IsType<ModbusDiagnostic>(o.Result.Error);
        Assert.Equal(("MS3102", (byte)6), (d.Code, d.FunctionCode));
    }

    [Fact]
    public async Task ConnectFailure()
    {
        var f = new FakeTransport { ConnectFailure = new System.Net.Sockets.SocketException(10061) };
        var o = await Run(Connect + "hr[0] = 1", f);
        Assert.Equal(("MS3103", 1), (o.Result.Error!.Code, o.Result.Error.Span.StartLine));
    }

    // ───────────── Stop / finally ─────────────

    [Fact]
    public async Task Stop_DuringLongDelay_StopsWithin100ms_AndRunsFinally()
    {
        var fake = new FakeTransport();
        var control = new ExecutionControl();
        var interp = Create(Compile(Connect + "coil[0] = ON\ndelay 1h\nfinally {\n  coil[0] = OFF\n}"), fake, control);
        var run = interp.RunAsync();
        await WaitUntil(() => fake.Coils[0]);
        await Task.Delay(50);
        var sw = Stopwatch.StartNew();
        control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.ElapsedMilliseconds < 100, $"停止花了 {sw.ElapsedMilliseconds}ms");
        Assert.Equal(FinishStatus.Stopped, result.Status);
        Assert.Equal(FinallyStatus.Completed, result.Finally!.Status);
        Assert.False(fake.Coils[0]);
        var events = interp.Events.Drain();
        Assert.Contains(events.OfType<LineExited>(), e => e.Span.StartLine == 3 && e.Result == LineResult.Stopped);
        Assert.IsType<ScriptFinished>(events[^1]);
    }

    [Fact]
    public async Task Stop_DuringWait_RunsFinally()
    {
        var fake = new FakeTransport();
        var control = new ExecutionControl();
        var interp = Create(Compile(Connect + "wait hr[0] == 1\nfinally {\n  hr[1] = 9\n}"), fake, control);
        var run = interp.RunAsync();
        await WaitUntil(() => fake.Calls.Count >= 2);
        control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FinishStatus.Stopped, result.Status);
        Assert.Equal(9, fake.HoldingRegisters[1]);
    }

    [Fact]
    public async Task Finally_RunsOnCompletedAndFailed()
    {
        var ok = await Run(Connect + "hr[0] = 1\nfinally {\n  hr[1] = 2\n}");
        Assert.Equal((FinishStatus.Completed, FinallyStatus.Completed, (ushort)2), (ok.Result.Status, ok.Result.Finally!.Status, ok.Fake.HoldingRegisters[1]));
        var bad = await Run(Connect + "fail \"x\"\nfinally {\n  hr[1] = 2\n}");
        Assert.Equal((FinishStatus.Failed, FinallyStatus.Completed, (ushort)2), (bad.Result.Status, bad.Result.Finally!.Status, bad.Fake.HoldingRegisters[1]));
    }

    [Fact]
    public async Task Finally_Timeout_IsReported()
    {
        var o = await Run(Connect + "hr[0] = 1\nfinally {\n  delay 10s\n  hr[1] = 2\n}",
            options: new InterpreterOptions { FinallyTimeout = TimeSpan.FromMilliseconds(200) });
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(FinallyStatus.TimedOut, o.Result.Finally!.Status);
        Assert.Equal("MS3301", o.Result.Finally.Error!.Code);
        Assert.Equal(0, o.Fake.HoldingRegisters[1]);
        Assert.InRange(o.Result.Finally.Elapsed.TotalMilliseconds, 150, 2000);
    }

    [Fact]
    public async Task Finally_Error_DoesNotOverrideStatus()
    {
        var f = new FakeTransport();
        f.InjectException(FC.WriteSingleCoil, 0, 4);
        var o = await Run(Connect + "fail \"main\"\nfinally {\n  coil[0] = OFF\n}", f);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal("main", o.Result.Error!.Message);
        Assert.Equal(FinallyStatus.Failed, o.Result.Finally!.Status);
        Assert.Equal(("MS3101", 4), (o.Result.Finally.Error!.Code, o.Result.Finally.Error.Span.StartLine));
        var fin = Assert.IsType<ScriptFinished>(o.Events[^1]);
        Assert.Equal(FinallyStatus.Failed, fin.Finally!.Status);
    }

    [Fact]
    public async Task NoFinally_ResultIsNull()
    {
        var o = await Run("log \"x\"");
        Assert.Null(o.Result.Finally);
    }

    // ───────────── 事件 ─────────────

    [Fact]
    public async Task Events_Order_ForSimpleScript()
    {
        var o = await Run(Connect + "hr[100] = 1234\nlog \"done\"");
        Assert.Equal(new[]
        {
            "Started",
            "Enter L1", "Exit L1 Ok",
            "Enter L2", "TX L2", "RX L2", "Exit L2 Ok",
            "Enter L3", "Log done", "Exit L3 Ok",
            "Finished Completed",
        }, o.Events.Select(Describe));
        var tx = o.Events.OfType<FrameSent>().Single();
        Assert.Equal("00 01 00 00 00 06 01 06 00 64 04 D2", ModbusFrames.ToHex(tx.Bytes));
    }

    [Fact]
    public async Task Events_LoopIterationsNested()
    {
        var o = await Run("repeat 2 as i {\n  repeat 2 as j {\n    log \"{i}{j}\"\n  }\n}", analyze: false);
        Assert.Equal(new[] { "Enter L3 [0,0]", "Enter L3 [0,1]", "Enter L3 [1,0]", "Enter L3 [1,1]" },
            o.Events.OfType<LineEntered>().Where(e => e.Span.StartLine == 3).Select(Describe));
    }

    [Fact]
    public async Task Events_FramesTaggedWithWhileLine()
    {
        var o = await Run(Connect + "while hr[0] < 2 {\n  hr[0] = hr[0] + 1\n}");
        var lines = o.Events.OfType<FrameSent>().Select(f => f.Span.StartLine).ToList();
        Assert.Equal(new[] { 2, 3, 3, 2, 3, 3, 2 }, lines);
    }
}
