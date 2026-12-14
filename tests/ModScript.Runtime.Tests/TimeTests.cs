using ModScript.Cli;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>經過時間 `elapsed`、Duration ÷ Duration、`wait … for`（D-052）的執行期語意與輸出。</summary>
public class TimeTests
{
    // ───────────── elapsed ─────────────

    [Fact]
    public async Task Elapsed_IsMonotonic_WholeMilliseconds_AndCoversDelay()
    {
        var o = await Run(Connect + """
            let t0 = elapsed
            delay 60ms
            let t1 = elapsed
            let dt = t1 - t0
            expect t1 >= t0
            log "{dt / 1ms}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        var ms = long.Parse(Assert.Single(o.Logs));
        Assert.InRange(ms, 60, 5000);                              // delay 至少等 60ms（D-016）
    }

    [Fact]
    public async Task Elapsed_PrintsAsWholeMilliseconds()
    {
        var o = await Run(Connect + "delay 5ms\nlog \"{elapsed}\"\n");
        var text = Assert.Single(o.Logs);
        Assert.Matches(@"^(\d+ms|\d+s|\d+m)$", text);            // 沒有小數
    }

    [Fact]
    public async Task Elapsed_KeepsCountingInFinally()
    {
        var o = await Run(Connect + "let t0 = elapsed\nfail \"x\"\nfinally {\n    expect elapsed >= 0ms\n    log \"finally {elapsed >= 0ms}\"\n}\n");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(["finally ON"], o.Logs);
    }

    // ───────────── Duration ÷ Duration ─────────────

    [Theory]
    [InlineData("1s / 1ms", "1000")]
    [InlineData("1999ms / 1s", "1")]              // 捨去小數
    [InlineData("2m / 30s", "4")]
    [InlineData("-1500ms / 1s", "-1")]            // 往 0 捨去
    public async Task DurationDivision_IsInt(string expr, string expected)
    {
        var o = await Run(Connect + $"let n = {expr}\nhr[0] = n * 0 + 1\nlog \"{{n}}\"\n");
        Assert.Equal([expected], o.Logs);
    }

    [Fact]
    public async Task DurationDivision_ByZero_IsMS3203()
    {
        var o = await Run(Connect + "let z = 0ms\nlet n = 1s / z\nlog \"{n}\"\n");
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal((RuntimeCodes.ArithmeticError, 3), (o.Result.Error!.Code, o.Result.Error.Span.StartLine));
    }

    [Fact]
    public async Task DurationDivision_CanBeWrittenToRegister()
    {
        var o = await Run(Connect + "let dt = 1234ms\nhr[0] = dt / 1ms\n");
        Assert.Equal(1234, o.Fake.HoldingRegisters[0]);
    }

    // ───────────── wait … for ─────────────

    /// <summary>每次讀 hr[0] 之前，依讀取次數把值設成 values[n]（超過就維持最後一個）。</summary>
    private static FakeTransport Sequence(params ushort[] values)
    {
        var fake = new FakeTransport();
        int n = 0;
        fake.BeforeRequest = c =>
        {
            if (c.FunctionCode == 3 && c.Start == 0)
                fake.HoldingRegisters[0] = values[Math.Min(n++, values.Length - 1)];
        };
        return fake;
    }

    [Fact]
    public async Task WaitFor_PassesAfterHeld_PollsAtDeadline()
    {
        // 一直成立：0、40、80ms 輪詢，到期剩 20ms 時縮短等待，100ms 再輪詢一次就過
        // （計時器較粗或第一次讀取較慢時，第 3 次輪詢就已經 ≥ 100ms）
        var o = await Run(Connect + "wait hr[0] == 1 for 100ms every 40ms timeout 5s\n", Sequence(1));
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        var waits = o.Events.OfType<LineWaiting>().ToList();
        Assert.InRange(waits.Count, 3, 4);
        Assert.All(waits, w => Assert.Equal(TimeSpan.FromMilliseconds(100), w.HoldFor));
        Assert.Equal(TimeSpan.Zero, waits[0].Held);
        Assert.True(waits[^1].Held >= TimeSpan.FromMilliseconds(100));
        Assert.True(waits.Zip(waits.Skip(1)).All(p => p.Second.Held > p.First.Held));
    }

    [Fact]
    public async Task WaitFor_ResetsWhenConditionDrops()
    {
        // 1、1、0、1、1、1…：第 3 次不成立就重新計時
        var o = await Run(Connect + "wait hr[0] == 1 for 60ms every 30ms timeout 5s\n", Sequence(1, 1, 0, 1));
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        var held = o.Events.OfType<LineWaiting>().Select(w => w.Held!.Value).ToList();
        Assert.Equal(TimeSpan.Zero, held[0]);
        Assert.True(held[1] > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, held[2]);                      // 不成立
        Assert.Equal(TimeSpan.Zero, held[3]);                      // 重新開始計時
        Assert.True(held[^1] >= TimeSpan.FromMilliseconds(60));
        Assert.True(held.Count >= 6);
    }

    [Fact]
    public async Task WaitFor_Timeout_ReportsLongestHeld()
    {
        var o = await Run(Connect + "let need = 1s\nwait hr[0] == 1 for need every 20ms timeout 150ms\n", Sequence(1, 1, 1, 0));   // 變數：不觸發 MS1126
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        var e = o.Result.Error!;
        Assert.Equal(RuntimeCodes.WaitTimeout, e.Code);
        Assert.Matches(@"wait 逾時（150ms，輪詢 \d+ 次，最後值 0，最長連續成立 \d+ms / 1s）", e.Message);
    }

    [Fact]
    public async Task WaitFor_Timeout_ElseFailMessage()
    {
        var o = await Run(Connect + "let need = 1s\nwait hr[0] == 1 for need every 20ms timeout 60ms else fail \"沒有穩定\"\n", Sequence(0));
        Assert.Equal(("MS3003", "沒有穩定"), (o.Result.Error!.Code, o.Result.Error.Message));
    }

    [Fact]
    public async Task WaitFor_EqualToTimeout_PassesEvenIfFirstReadIsSlow()
    {
        // 第一次讀取花 80ms：連續成立的起點是輪詢開始的時間（和逾時同一個起點），不是讀完的時間
        var fake = new FakeTransport();
        fake.HoldingRegisters[0] = 1;
        int reads = 0;
        fake.BeforeRequest = c =>
        {
            if (c.FunctionCode == 3 && reads++ == 0) Thread.Sleep(80);
        };
        var o = await Run(Connect + "wait hr[0] == 1 for 200ms every 50ms timeout 200ms\n", fake);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.True(o.Events.OfType<LineWaiting>().Last().Held >= TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task WaitFor_Zero_IsPlainWait()
    {
        var o = await Run(Connect + "wait hr[0] == 1 for 0ms timeout 1s\n", Sequence(1));
        var w = Assert.Single(o.Events.OfType<LineWaiting>());
        Assert.Null(w.Held);
        Assert.Null(w.HoldFor);
    }

    [Fact]
    public async Task PlainWait_HasNoHeld()
    {
        var o = await Run(Connect + "wait hr[0] == 1 timeout 1s\n", Sequence(0, 1));
        Assert.All(o.Events.OfType<LineWaiting>(), w => Assert.Null(w.HoldFor));
    }

    [Fact]
    public async Task WaitFor_ValueFromExpression()
    {
        var o = await Run(Connect + "let need = 30ms\nwait hr[0] == 1 for need * 2 every 20ms timeout 5s\n", Sequence(1));
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.All(o.Events.OfType<LineWaiting>(), w => Assert.Equal(TimeSpan.FromMilliseconds(60), w.HoldFor));
    }

    // ───────────── 輸出格式 ─────────────

    [Theory]
    [InlineData(0, "0ms")]
    [InlineData(450.9, "450ms")]
    [InlineData(999.9, "999ms")]
    [InlineData(1000, "1s")]
    [InlineData(6049, "6s")]
    [InlineData(6150, "6.1s")]
    [InlineData(125_000, "125s")]
    public void FormatMeasured(double ms, string expected) =>
        Assert.Equal(expected, ValueFormatter.FormatMeasured(TimeSpan.FromMilliseconds(ms)));

    [Fact]
    public void HeldText()
    {
        var span = new Language.SourceSpan(1, 1, 1, 2);
        Assert.Equal("已成立 6.1s / 10s",
            ValueFormatter.HeldText(new LineWaiting(DateTimeOffset.Now, span, 3, "1", TimeSpan.FromMilliseconds(6123), TimeSpan.FromSeconds(10))));
        Assert.Null(ValueFormatter.HeldText(new LineWaiting(DateTimeOffset.Now, span, 3, "1")));
    }

    [Fact]
    public async Task Cli_Trace_ShowsHeld()
    {
        var path = Path.Combine(Path.GetTempPath(), $"modscript-time-{Guid.NewGuid():N}.mbs");
        File.WriteAllText(path, Connect + "hr[0] = 1\nwait hr[0] == 1 for 50ms every 20ms timeout 1s\n");
        try
        {
            var o = new StringWriter();
            var fake = new FakeTransport();
            var app = new CliApp(o, new StringWriter()) { TransportFactory = new DelegateTransportFactory(_ => fake) };
            Assert.Equal(0, await app.RunAsync(["run", path, "--trace"]).WaitAsync(TimeSpan.FromSeconds(30)));
            var waits = o.ToString().Replace("\r\n", "\n").Split('\n').Where(l => l.TrimStart().StartsWith("WAIT")).ToList();
            Assert.Equal("WAIT #1 1（已成立 0ms / 50ms）", waits[0].Trim());
            Assert.Matches(@"^WAIT #\d+ 1（已成立 \d+ms / 50ms）$", waits[^1].Trim());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LogFile_TraceWaitLine_ShowsHeld()
    {
        var f = new Logging.RunLogFormatter("t.mbs", simulated: true, trace: true);
        var lines = f.Format(new LineWaiting(DateTimeOffset.Now, new Language.SourceSpan(4, 1, 4, 2), 2, "1",
            TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)));
        Assert.EndsWith("WAIT #2 1（已成立 250ms / 1s）", Assert.Single(lines));
    }
}
