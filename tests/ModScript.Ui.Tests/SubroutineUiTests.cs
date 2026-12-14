using System.Reactive.Linq;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>副程式（D-051）在 GUI 的行狀態、狀態列與 Step Over / Into / Out。</summary>
public class SubroutineUiTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    // 1 connect / 2 sub f() { / 3 hr[0] = 1 / 4 hr[1] = 2 / 5 } / 6 f() / 7 hr[2] = 3 / 8 f()
    private const string Script = C + "sub f() {\n    hr[0] = hr[0] + 1\n    hr[1] = 2\n}\nf()\nhr[2] = 3\nf()\n";

    [Fact]
    public void Tracker_LoopCountsInsideSub_UseSubOwnLoops()
    {
        var script = ScriptCompiler.Compile(C + "sub f() {\n    repeat 3 as j {\n        hr[j] = 1\n    }\n}\nrepeat 2 as i {\n    f()\n}\n").Script!;
        var t = new LineStateTracker();
        t.Reset(script);
        var stack = new[] { new CallFrame("f", L(8)) };
        t.Apply(new LineEntered(At(0), L(8), [1]));
        t.Apply(new LineEntered(At(0), L(4), [2], stack));
        Assert.Equal(2, t.LoopCountOf(7));     // 主程式的 repeat：第 2 圈
        Assert.Equal(3, t.LoopCountOf(3));     // 副程式內的 repeat：第 3 圈
    }

    [Fact]
    public void Tracker_PausedCallStack_FromPausedEvent()
    {
        var t = new LineStateTracker();
        t.Reset(null);
        t.Apply(new Paused(At(0), L(3), PauseReason.Step, [new CallFrame("f", L(6))]));
        Assert.Equal("f", Assert.Single(t.PausedCallStack).Name);
        t.Apply(new LineEntered(At(0), L(3), []));
        Assert.Empty(t.PausedCallStack);
    }

    [Fact]
    public Task StepInto_StepOut_StepOver() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(Script);
        Assert.False(VmFixture.CanExecute(vm.StepOutCommand));    // 閒置時沒有副程式可跳出

        await vm.StepIntoCommand.Execute();                        // 閒置時：以單步開始
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine == 1);
        await vm.StepIntoCommand.Execute();
        await WaitUntil(() => vm.Editor.Tracker.PausedLine == 6);
        await vm.StepIntoCommand.Execute();
        await WaitUntil(() => vm.Editor.Tracker.PausedLine == 3);
        Assert.Contains("在 f 內", vm.StatusText);
        Assert.Contains("呼叫路徑：第 6 行 f", vm.StatusText);
        Assert.Contains("Shift+F11 跳出", vm.StatusText);
        Assert.True(VmFixture.CanExecute(vm.StepOutCommand));
        Assert.Equal(LineStatus.Running, vm.Editor.Tracker.StatusOf(6));   // 呼叫那一行還在執行中

        await vm.StepOutCommand.Execute();
        await WaitUntil(() => vm.Editor.Tracker.PausedLine == 7);
        Assert.DoesNotContain("在 f 內", vm.StatusText);
        Assert.Equal(2, f.Transports.Device.HoldingRegisters[1]);         // 副程式剩下的部分已經跑完

        await vm.StepCommand.Execute();                                     // F10：Step Over
        await WaitUntil(() => vm.Editor.Tracker.PausedLine == 8);
        await vm.StepCommand.Execute();                                     // 呼叫那一行整個執行完，script 結束
        await WaitUntil(() => vm.StateText == "完成");
        Assert.Equal(2, f.Transports.Device.HoldingRegisters[0]);
    });

    [Fact]
    public Task FailureInSub_MarksBothLinesRed_AndOutputShowsCallPath() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "sub f(x) {\n    expect x > 1 else fail \"太小\"\n}\nf(0)\n");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.StateText == "失敗");
        Assert.Equal(LineStatus.Failed, vm.Editor.Tracker.StatusOf(3));
        Assert.Equal(LineStatus.Failed, vm.Editor.Tracker.StatusOf(5));
        Assert.Contains(vm.Output.Entries, e => e.Kind == OutputKind.Error && e.Message.Contains("（呼叫路徑：第 5 行 f）"));
    });
}
