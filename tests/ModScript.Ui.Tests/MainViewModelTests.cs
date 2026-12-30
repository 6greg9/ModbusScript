using System.Reactive.Linq;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

public class MainViewModelTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    [Fact]
    public Task Run_Completes_UpdatesViews() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 5\nrepeat 2 as i {\n  log \"i={i}\"\n  delay 10ms\n}");
        Assert.True(VmFixture.CanExecute(vm.RunCommand));
        Assert.False(VmFixture.CanExecute(vm.PauseCommand));
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Output.Entries.Any(e => e.Message == "完成"));
        await WaitUntil(() => vm.RunState == RunState.Idle);

        Assert.Equal(new[] { "i=0", "i=1" }, vm.Output.Entries.Where(e => e.Kind == OutputKind.Log).Select(e => e.Message));
        Assert.True(vm.Editor.Tracker.IsEmpty);                  // 成功跑完：綠色與圈數都清掉
        Assert.Equal(LineStatus.None, vm.Editor.Tracker.StatusOf(2));
        Assert.Null(vm.Editor.Tracker.LoopCountOf(3));
        Assert.Equal(5, f.Transports.Device.HoldingRegisters[0]);
        Assert.Equal("hr[0] = 5", vm.Packets.Groups.Single().LineText);
        Assert.Equal("完成", vm.StateText);
        Assert.False(vm.Editor.IsReadOnly);
        Assert.True(VmFixture.CanExecute(vm.RunCommand));
    });

    [Fact]
    public Task Commands_FollowRunState() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "loop {\n  delay 20ms\n}");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Running);
        Assert.True(vm.Editor.IsReadOnly);
        Assert.False(VmFixture.CanExecute(vm.RunCommand));
        Assert.False(VmFixture.CanExecute(vm.StepCommand));
        Assert.True(VmFixture.CanExecute(vm.PauseCommand));
        Assert.True(VmFixture.CanExecute(vm.StopCommand));
        Assert.False(vm.NewCommand.CanExecute(null));
        Assert.False(vm.OpenCommand.CanExecute(null));

        await vm.PauseCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine is not null);
        Assert.True(VmFixture.CanExecute(vm.RunCommand));
        Assert.True(VmFixture.CanExecute(vm.StepCommand));
        Assert.False(VmFixture.CanExecute(vm.PauseCommand));
        Assert.Contains("暫停", vm.StatusText);

        await vm.StopCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
        Assert.Equal("已停止", vm.StateText);
        Assert.True(vm.NewCommand.CanExecute(null));
    });

    [Fact]
    public Task Step_FromIdle_PausesAtFirstLine() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 1\nhr[0] = 2");
        await vm.StepCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine == 1);
        await vm.StepCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine == 2);
        Assert.Equal(LineStatus.Done, vm.Editor.Tracker.StatusOf(1));
        Assert.Contains("L2", vm.StatusText);
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
        Assert.Equal(2, f.Transports.Device.HoldingRegisters[0]);
    });

    [Fact]
    public Task Breakpoints_FromEditor_ReachService_AndFollowEdits() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 1\nhr[0] = 2\nhr[0] = 3");
        vm.Editor.ToggleBreakpoint(3);
        Assert.Equal(new[] { 3 }, f.Run.Breakpoints);

        vm.Editor.Document.Insert(0, "// comment\n");          // 斷點跟著文字下移
        Assert.Equal(new[] { 4 }, vm.Editor.BreakpointLines);
        Assert.Equal(new[] { 4 }, f.Run.Breakpoints);

        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine is not null);
        Assert.Equal(4, vm.Editor.Tracker.PausedLine);
        Assert.Equal(1, f.Transports.Device.HoldingRegisters[0]);

        vm.Editor.ToggleBreakpoint(4);
        vm.Editor.ToggleBreakpoint(5);
        Assert.Equal(new[] { 5 }, f.Run.Breakpoints);
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine == 5);
        vm.Editor.ClearBreakpointsCommand.Execute(null);
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
        Assert.Equal(3, f.Transports.Device.HoldingRegisters[0]);
    });

    [Fact]
    public Task StaticErrors_BlockRun_ShowProblems() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load("delay 5\nhr[0] = x");
        await vm.RunCommand.Execute();
        Assert.Equal(RunState.Idle, vm.RunState);
        Assert.Equal(MainViewModel.ProblemsTab, vm.SelectedBottomTab);
        Assert.Equal(3, vm.Problems.ErrorCount);   // MS1109、MS1101、MS1108
        Assert.Contains("3 錯誤", vm.Problems.Header);
        Assert.Contains(vm.Output.Entries, e => e.Kind == OutputKind.Error && e.Message.Contains("靜態檢查失敗"));
        Assert.Null(f.Run.Completion);
    });

    [Fact]
    public Task LiveCheck_UpdatesProblemsAfterTyping() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load("log \"ok\"");
        await WaitUntil(() => vm.Problems.Items.Count == 0 && vm.Editor.Diagnostics.Count == 0);
        vm.Editor.Document.Insert(vm.Editor.Document.TextLength, "\nlet unused = 1");
        await WaitUntil(() => vm.Problems.Items.Count == 1);
        Assert.Equal("MS2003", vm.Problems.Items[0].Code);
        Assert.Equal(1, vm.Problems.WarningCount);
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public Task Failure_IsReported_AndRevealed() => OnDispatcher(async s =>
    {
        var device = new FakeTransport();
        device.InjectException(ModbusFunctionCodes.ReadHoldingRegisters, 50, 2);
        var f = VmFixture.Create(s, device);
        var vm = f.Vm;
        int? revealed = null;
        vm.Editor.RevealRequested += (_, l) => revealed = l;
        vm.Editor.Load(C + "log \"a\"\nlet v = hr[50]\nlog \"{v}\"");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.StateText == "失敗");
        Assert.Equal(LineStatus.Failed, vm.Editor.Tracker.StatusOf(3));
        Assert.Equal(3, revealed);
        Assert.StartsWith("失敗：L3 MS3101", vm.StatusText);
        Assert.True(vm.Packets.Groups.Last().HasException);
    });

    [Fact]
    public Task Wait_IsCollapsedInPackets_AndShownInEditor() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "wait hr[1] == 1 every 10ms");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Packets.Groups.FirstOrDefault()?.PollCount >= 5);
        Assert.Equal(LineStatus.Waiting, vm.Editor.Tracker.StatusOf(2));
        var g = vm.Packets.Groups.Single();
        Assert.True(g.IsWait);
        Assert.StartsWith("×", g.Summary);
        f.Transports.Device.HoldingRegisters[1] = 1;
        await WaitUntil(() => vm.RunState == RunState.Idle);
        Assert.EndsWith("最後值 1", vm.Packets.Groups.Single().Summary);
    });

    [Fact]
    public Task Open_Save_DirtyTracking() => OnDispatcher(async s =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "modscript-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var f = VmFixture.Create(s);
            var vm = f.Vm;
            var path = Path.Combine(dir, "a.mbs");
            await File.WriteAllTextAsync(path, "log \"from file\"\n");
            f.Dialogs.OpenPath = path;
            Assert.False(vm.IsDirty);
            await vm.OpenCommand.ExecuteAsync(null);
            Assert.Equal("a.mbs", vm.DocumentName);
            Assert.Equal("log \"from file\"\n", vm.Editor.Document.Text);
            Assert.False(vm.IsDirty);
            Assert.Equal("a.mbs — ModScript", vm.Title);

            vm.Editor.Document.Insert(0, "// x\n");
            Assert.True(vm.IsDirty);
            Assert.EndsWith("*", vm.Title.Split(' ')[1]);
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.IsDirty);
            Assert.Equal("// x\nlog \"from file\"\n", await File.ReadAllTextAsync(path));

            // 有未儲存變更時開新檔，選取消 → 不動
            vm.Editor.Document.Insert(0, "// y\n");
            f.Dialogs.SaveChoice = SaveChoice.Cancel;
            await vm.NewCommand.ExecuteAsync(null);
            Assert.StartsWith("// y", vm.Editor.Document.Text);
            Assert.Equal(1, f.Dialogs.AskSaveCount);

            f.Dialogs.SaveChoice = SaveChoice.Discard;
            await vm.NewCommand.ExecuteAsync(null);
            Assert.Equal("未命名.mbs", vm.DocumentName);
            Assert.False(vm.IsDirty);

            // 另存
            f.Dialogs.SavePath = Path.Combine(dir, "b.mbs");
            await vm.SaveAsCommand.ExecuteAsync(null);
            Assert.True(File.Exists(f.Dialogs.SavePath));
            Assert.Equal("b.mbs", vm.DocumentName);
        }
        finally { Directory.Delete(dir, true); }
    });

    [Fact]
    public Task ConfirmClose_WhileRunning_StopsAndRunsFinally() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "coil[0] = ON\ndelay 1h\nfinally {\n  coil[0] = OFF\n}");
        await vm.RunCommand.Execute();
        await WaitUntil(() => f.Transports.Device.Coils[0]);

        f.Dialogs.ConfirmResult = false;
        Assert.False(await vm.ConfirmCloseAsync());
        Assert.Equal(RunState.Running, f.Run.State);

        f.Dialogs.ConfirmResult = true;
        f.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await vm.ConfirmCloseAsync());
        Assert.False(f.Transports.Device.Coils[0]);
        Assert.Equal(RunState.Idle, f.Run.State);
    });

    [Fact]
    public Task EditingAfterRun_ClearsLineStates() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 1\nrepeat 2 as i {\n  hr[1] = i\n}\nfail \"stop here\"");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle && vm.StateText == "失敗");
        Assert.Equal(LineStatus.Failed, vm.Editor.Tracker.StatusOf(6));   // 失敗的紅色保留
        Assert.Equal(LineStatus.None, vm.Editor.Tracker.StatusOf(2));     // 完成的綠色已清掉
        Assert.Null(vm.Editor.Tracker.LoopCountOf(3));

        int redraws = 0;
        vm.Editor.VisualsChanged += (_, _) => redraws++;
        vm.Editor.Document.Insert(0, "// 新增一行，行號全部往下移\n");
        Assert.True(vm.Editor.Tracker.IsEmpty);
        Assert.Equal(LineStatus.None, vm.Editor.Tracker.StatusOf(6));
        Assert.Equal(1, redraws);

        vm.Editor.Document.Insert(0, " ");                 // 已經清空，不需要再重繪
        Assert.Equal(1, redraws);
    });

    [Fact]
    public Task LineStates_NotClearedWhileRunning() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 1\nhr[0] = 2");
        vm.Editor.ToggleBreakpoint(3);
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Editor.Tracker.PausedLine == 3 && vm.Editor.IsReadOnly);
        Assert.Equal(LineStatus.Done, vm.Editor.Tracker.StatusOf(2));

        vm.Editor.Document.Insert(vm.Editor.Document.TextLength, "\n");   // 執行中（唯讀）不清除
        Assert.Equal(LineStatus.Done, vm.Editor.Tracker.StatusOf(2));
        Assert.Equal(3, vm.Editor.Tracker.PausedLine);

        await vm.StopCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
    });

    [Fact]
    public Task Format_RewritesText_KeepsBreakpoints_SingleUndo() => OnDispatcher(s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load("\n\nconnect tcp \"h\"\n\n\n\nrepeat 3 as i{\nhr[i]=i*10\n}\n");
        vm.Editor.ToggleBreakpoint(8);                     // hr[i]=i*10
        int? revealed = null;
        vm.Editor.RevealRequested += (_, l) => revealed = l;

        vm.FormatCommand.Execute(8);
        Assert.Equal("connect tcp \"h\"\n\n\n\nrepeat 3 as i {\n    hr[i] = i * 10\n}\n", vm.Editor.Document.Text);
        Assert.Equal(new[] { 6 }, vm.Editor.BreakpointLines);
        Assert.Equal(new[] { 6 }, f.Run.Breakpoints);
        Assert.Equal(6, revealed);
        Assert.True(vm.IsDirty);
        Assert.StartsWith("已格式化", vm.StatusText);

        vm.FormatCommand.Execute(null);                    // 已經格式化 → 不變
        Assert.Equal("格式已正確", vm.StatusText);

        vm.Editor.Document.UndoStack.Undo();               // 一次復原整個格式化
        Assert.StartsWith("\n\nconnect", vm.Editor.Document.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Format_WithSyntaxError_LeavesTextAndShowsProblems() => OnDispatcher(s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load("let a=1\nloop { delay 1s }\n");
        vm.FormatCommand.Execute(null);
        Assert.Equal("let a=1\nloop { delay 1s }\n", vm.Editor.Document.Text);
        Assert.Equal(MainViewModel.ProblemsTab, vm.SelectedBottomTab);
        Assert.True(vm.Problems.ErrorCount > 0);
        Assert.Contains("無法格式化", vm.StatusText);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Format_DisabledWhileRunning() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "loop {\n  delay 20ms\n}");
        Assert.True(vm.FormatCommand.CanExecute(null));
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Running);
        Assert.False(vm.FormatCommand.CanExecute(null));
        await vm.StopCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
        Assert.True(vm.FormatCommand.CanExecute(null));
    });

    [Fact]
    public Task DeviceMode_WhenSimulatorUnchecked() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        f.Vm.UseSimulator = false;
        f.Vm.Editor.Load("log \"x\"");
        await f.Vm.RunCommand.Execute();
        await WaitUntil(() => f.Vm.RunState == RunState.Idle && f.Vm.StateText == "完成");
        Assert.Equal(1, f.Transports.DeviceRequests);
    });
}
