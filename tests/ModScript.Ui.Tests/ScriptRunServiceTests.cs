using System.Collections.Concurrent;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Services;

namespace ModScript.Ui.Tests;

public class ScriptRunServiceTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static (ScriptRunService svc, FixedDeviceProvider tp, ConcurrentQueue<RunState> states, ConcurrentQueue<IList<ExecEvent>> batches) Create()
    {
        var tp = new FixedDeviceProvider(new FakeTransport());
        var svc = new ScriptRunService(tp);
        var states = new ConcurrentQueue<RunState>();
        var batches = new ConcurrentQueue<IList<ExecEvent>>();
        svc.StateChanges.Subscribe(states.Enqueue);
        svc.EventBatches.Subscribe(batches.Enqueue);
        return (svc, tp, states, batches);
    }

    [Fact]
    public async Task Start_RunsToCompletion_LastBatchHasFinished()
    {
        var (svc, tp, states, batches) = Create();
        var r = svc.Start(new RunRequest(C + "hr[0] = 7\nlog \"x\"", Transport: TransportMode.Simulated));
        Assert.True(r.Started);
        var result = await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Completed, result.Status);
        Assert.Equal(RunState.Idle, svc.State);
        Assert.Equal(new[] { RunState.Idle, RunState.Running, RunState.Idle }, states);
        Assert.IsType<ScriptFinished>(batches.Last().Last());
        Assert.Equal(7, tp.Device.HoldingRegisters[0]);
    }

    [Fact]
    public void Start_WithErrors_DoesNotRun()
    {
        var (svc, tp, states, _) = Create();
        var r = svc.Start(new RunRequest("delay 5"));
        Assert.False(r.Started);
        Assert.Equal("MS1109", r.Compilation.Diagnostics.Single().Code);
        Assert.Equal(RunState.Idle, svc.State);
        Assert.Null(svc.Completion);
    }

    [Fact]
    public async Task Start_WhileRunning_Throws()
    {
        var (svc, _, _, _) = Create();
        svc.Start(new RunRequest(C + "delay 5s", Transport: TransportMode.Simulated));
        Assert.Throws<InvalidOperationException>(() => svc.Start(new RunRequest("log \"x\"")));
        await svc.StopAndWaitAsync();
    }

    [Fact]
    public async Task Batches_AreThrottled()
    {
        var (svc, _, _, batches) = Create();
        svc.Start(new RunRequest(C + "repeat 300 as i {\n  hr[i] = i\n}", Transport: TransportMode.Simulated));
        await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(20));
        var events = batches.Sum(b => b.Count);
        Assert.True(events > 1200, $"{events}");
        Assert.True(batches.Count < events / 10, $"{batches.Count} 批 / {events} 個事件");
    }

    [Fact]
    public async Task Breakpoint_PausesThenResume()
    {
        var (svc, tp, _, _) = Create();
        svc.Start(new RunRequest(C + "hr[0] = 1\nhr[0] = 2\nhr[0] = 3", Breakpoints: [3], Transport: TransportMode.Simulated));
        await TestSupport.WaitUntil(() => svc.State == RunState.Paused);
        Assert.Equal(1, tp.Device.HoldingRegisters[0]);
        svc.Resume();
        await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, tp.Device.HoldingRegisters[0]);
    }

    [Fact]
    public async Task StartPaused_ThenStep()
    {
        var (svc, tp, _, batches) = Create();
        svc.Start(new RunRequest(C + "hr[0] = 1\nhr[0] = 2", StartPaused: true, Transport: TransportMode.Simulated));
        await TestSupport.WaitUntil(() => svc.State == RunState.Paused);
        svc.Step();                                   // 執行 connect，停在 L2
        await TestSupport.WaitUntil(() => svc.State == RunState.Paused && batches.SelectMany(b => b).OfType<Paused>().Count() == 2);
        Assert.Equal(0, tp.Device.HoldingRegisters[0]);
        svc.Step();
        await TestSupport.WaitUntil(() => tp.Device.HoldingRegisters[0] == 1);
        svc.Resume();
        await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, tp.Device.HoldingRegisters[0]);
    }

    [Fact]
    public async Task SetBreakpoints_WhileRunning_AppliesImmediately()
    {
        var (svc, _, _, _) = Create();
        svc.Start(new RunRequest(C + "loop {\n  hr[0] = hr[0] + 1\n  delay 20ms\n}", Transport: TransportMode.Simulated));
        await Task.Delay(100);
        Assert.Equal(RunState.Running, svc.State);
        svc.SetBreakpoints([3]);
        await TestSupport.WaitUntil(() => svc.State == RunState.Paused);
        Assert.Equal(new[] { 3 }, svc.Breakpoints);
        await svc.StopAndWaitAsync();
        Assert.Equal(RunState.Idle, svc.State);
    }

    [Fact]
    public async Task Stop_GoesThroughStopping_RunsFinally()
    {
        var (svc, tp, states, _) = Create();
        svc.Start(new RunRequest(C + "coil[0] = ON\ndelay 1h\nfinally {\n  coil[0] = OFF\n}", Transport: TransportMode.Simulated));
        await TestSupport.WaitUntil(() => tp.Device.Coils[0]);
        svc.Stop();
        Assert.Equal(RunState.Stopping, svc.State);
        var result = await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Stopped, result.Status);
        Assert.False(tp.Device.Coils[0]);
        Assert.Equal(new[] { RunState.Idle, RunState.Running, RunState.Stopping, RunState.Idle }, states);
    }

    [Fact]
    public async Task DeviceMode_UsesDeviceTransport()
    {
        var (svc, tp, _, _) = Create();
        svc.Start(new RunRequest("log \"x\""));
        await svc.Completion!;
        Assert.Equal(1, tp.DeviceRequests);
    }

    [Fact]
    public void TransportProvider_SimulatedCreatesFreshDevice()
    {
        var p = new TransportProvider();
        var f1 = p.Get(TransportMode.Simulated);
        var n1 = p.Simulation;
        Assert.Same(n1, f1);
        var t1 = (FakeTransport)f1.Create(new ConnectOptions());
        var t2 = (FakeTransport)f1.Create(new ConnectOptions());
        Assert.Same(t1.Memory(1), t2.Memory(1));       // 同一次執行內重新 connect 仍是同一台裝置
        Assert.NotSame(t1.Memory(1), t1.Memory(2));    // 記憶體依 unit 分開（D-049）
        p.Get(TransportMode.Simulated);
        Assert.NotSame(n1, p.Simulation);
        Assert.IsType<NModbusTransportFactory>(p.Get(TransportMode.Device));
    }

    [Fact]
    public async Task FileService_RoundTripsUtf8WithoutBom()
    {
        var path = Path.Combine(Path.GetTempPath(), $"modscript-{Guid.NewGuid():N}.mbs");
        try
        {
            var files = new ScriptFileService();
            await files.SaveAsync(path, "log \"中文\"\r\n");
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.NotEqual(0xEF, bytes[0]);
            Assert.Equal("log \"中文\"\r\n", await files.LoadAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CheckService_ReturnsDiagnostics()
    {
        var r = await new ScriptCheckService().CheckAsync("let a = 1");
        Assert.Equal("MS2003", r.Diagnostics.Single().Code);
    }
}
