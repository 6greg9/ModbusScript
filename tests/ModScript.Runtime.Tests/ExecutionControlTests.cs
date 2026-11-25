using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

public class ExecutionControlTests
{
    private const string Script = """
        let a = 1
        repeat 2 as i {
            log "{a + i}"
        }
        log "end"
        """;

    /// <summary>每次停下時呼叫 onPause，直到 script 結束。</summary>
    private static async Task<(ScriptResult, List<ExecEvent>)> Drive(string src, ExecutionControl control, Action<Paused, ExecutionControl> onPause)
    {
        var interp = Create(ParseOnly(src), new FakeTransport(), control);
        var run = interp.RunAsync();
        var events = new List<ExecEvent>();
        await foreach (var e in interp.Events.ReadAllAsync().WithCancellation(new CancellationTokenSource(10_000).Token))
        {
            events.Add(e);
            if (e is Paused p) onPause(p, control);
        }
        return (await run, events);
    }

    [Fact]
    public async Task Step_StopsBeforeEveryStatement_EnteringBlocks()
    {
        var (result, events) = await Drive(Script, new ExecutionControl(startPaused: true), (_, c) => c.Step());
        Assert.Equal(FinishStatus.Completed, result.Status);
        var paused = events.OfType<Paused>().Select(p => (p.Span.StartLine, p.Reason)).ToList();
        Assert.Equal(new[] { 1, 2, 3, 3, 5 }, paused.Select(p => p.StartLine));
        Assert.All(paused, p => Assert.Equal(PauseReason.Step, p.Reason));

        // Paused 一定在對應的 LineEntered 之前
        var seq = events.Where(e => e is Paused or LineEntered).Select(Describe).ToList();
        Assert.Equal(new[]
        {
            "Paused L1 Step", "Enter L1",
            "Paused L2 Step", "Enter L2",
            "Paused L3 Step", "Enter L3 [0]",
            "Paused L3 Step", "Enter L3 [1]",
            "Paused L5 Step", "Enter L5",
        }, seq);
    }

    [Fact]
    public async Task Breakpoint_StopsBeforeLine_EachTime()
    {
        var control = new ExecutionControl();
        control.SetBreakpoint(3);
        var (result, events) = await Drive(Script, control, (_, c) => c.Run());
        Assert.Equal(FinishStatus.Completed, result.Status);
        var seq = events.Select(Describe).Where(s => s.StartsWith("Paused") || s.StartsWith("Log")).ToList();
        Assert.Equal(new[] { "Paused L3 Breakpoint", "Log 1", "Paused L3 Breakpoint", "Log 2", "Log end" }, seq);
    }

    [Fact]
    public async Task Breakpoint_ThenStep()
    {
        var control = new ExecutionControl();
        control.SetBreakpoint(2);
        int n = 0;
        var (_, events) = await Drive(Script, control, (_, c) => { if (n++ == 0) c.Step(); else c.Run(); });
        Assert.Equal(new[] { "Paused L2 Breakpoint", "Paused L3 Step" }, events.OfType<Paused>().Select(Describe));
    }

    [Fact]
    public void ToggleBreakpoint()
    {
        var c = new ExecutionControl();
        Assert.True(c.ToggleBreakpoint(4));
        Assert.Equal(new[] { 4 }, c.Breakpoints);
        Assert.False(c.ToggleBreakpoint(4));
        Assert.Empty(c.Breakpoints);
    }

    [Fact]
    public async Task Pause_StopsAfterCurrentStatement_WithoutInterruptingIt()
    {
        var fake = new FakeTransport();
        var control = new ExecutionControl();
        var interp = Create(Compile(Connect + "delay 200ms\nhr[0] = 1\nhr[1] = 2"), fake, control);
        var run = interp.RunAsync();
        await Task.Delay(50);
        control.Pause();                                    // delay 進行中
        await WaitUntil(() => control.State == ExecutionState.Paused);
        Assert.Equal(3, control.PausedAt!.Value.StartLine); // delay 完成後停在下一行之前
        Assert.Empty(fake.Calls);
        control.Run();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FinishStatus.Completed, result.Status);
        var seq = interp.Events.Drain().Where(e => e is Paused or LineExited).Select(Describe).ToList();
        Assert.Equal(new[] { "Exit L1 Ok", "Exit L2 Ok", "Paused L3 Pause", "Exit L3 Ok", "Exit L4 Ok" }, seq);
    }

    [Fact]
    public async Task Stop_WhilePaused_RunsFinally()
    {
        var fake = new FakeTransport();
        var control = new ExecutionControl();
        control.SetBreakpoint(3);
        control.SetBreakpoint(5);   // finally 內的斷點不會停（見 decisions）
        var interp = Create(Compile(Connect + "hr[0] = 1\nhr[0] = 2\nfinally {\n  hr[1] = 3\n}"), fake, control);
        var run = interp.RunAsync();
        await WaitUntil(() => control.State == ExecutionState.Paused);
        control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FinishStatus.Stopped, result.Status);
        Assert.Equal((ushort)1, fake.HoldingRegisters[0]);
        Assert.Equal((ushort)3, fake.HoldingRegisters[1]);
    }

    [Fact]
    public async Task Run_FromStartPaused()
    {
        var (result, events) = await Drive(Script, new ExecutionControl(startPaused: true), (_, c) => c.Run());
        Assert.Equal(FinishStatus.Completed, result.Status);
        Assert.Single(events.OfType<Paused>());
    }
}

public class ExecEventQueueTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.Now;
    private static FrameSent Frame(int n) => new(T, new SourceSpan(n, 1, n, 2), [(byte)n]);
    private static LogEmitted Log(string m) => new(T, SourceSpan.None, m);

    [Fact]
    public void Full_DropsOldestFrame_KeepsOthers()
    {
        var q = new ExecEventQueue(3);
        q.Write(Frame(1));
        q.Write(Log("a"));
        q.Write(Frame(2));
        q.Write(Log("b"));        // 滿了 → 丟 Frame(1)
        q.Write(Frame(3));        // 滿了 → 丟 Frame(2)
        var items = q.Drain();
        Assert.Equal(new ExecEvent[] { items[0], items[1], items[2] }, items);
        Assert.Equal(new[] { "Log a", "Log b", "TX L3" }, items.Select(TestHelpers.Describe));
        Assert.Equal(2, q.DroppedCount);
    }

    [Fact]
    public void Full_OfNonDroppable_GrowsInsteadOfDropping()
    {
        var q = new ExecEventQueue(2);
        q.Write(Log("a"));
        q.Write(Log("b"));
        q.Write(Log("c"));
        q.Write(Frame(1));        // 沒有可丟的舊事件 → 丟掉這筆新 frame
        Assert.Equal(new[] { "Log a", "Log b", "Log c" }, q.Drain().Select(TestHelpers.Describe));
        Assert.Equal(1, q.DroppedCount);
    }

    [Fact]
    public async Task ReadAllAsync_EndsOnComplete()
    {
        var q = new ExecEventQueue();
        var reader = Task.Run(async () =>
        {
            var list = new List<ExecEvent>();
            await foreach (var e in q.ReadAllAsync()) list.Add(e);
            return list;
        });
        for (int i = 0; i < 100; i++) q.Write(Log(i.ToString()));
        q.Complete();
        var all = await reader.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(100, all.Count);
    }

    [Fact]
    public async Task SlowReader_DoesNotSlowInterpreter()
    {
        // 容量 50，script 產生大量 frame；不讀取也能跑完，且 log 全部保留
        var fake = new FakeTransport();
        var interp = TestHelpers.Create(TestHelpers.Compile(TestHelpers.Connect + "repeat 200 as i {\n  hr[0] = i\n  log \"{i}\"\n}"),
            fake, options: new InterpreterOptions { EventCapacity = 50 });
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Completed, result.Status);
        var events = interp.Events.Drain();
        Assert.Equal(200, events.OfType<LogEmitted>().Count());
        Assert.True(interp.Events.DroppedCount > 0);
        Assert.IsType<ScriptFinished>(events[^1]);
    }
}
