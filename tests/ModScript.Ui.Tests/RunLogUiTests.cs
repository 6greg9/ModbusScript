using System.Reactive.Linq;
using ModScript.Runtime.Logging;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>GUI 的 log 檔、匯出與設定檔位置（D-046）。</summary>
public class RunLogUiTests : IDisposable
{
    private const string C = "connect tcp \"127.0.0.1\"\n";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modscript-ui-log-" + Guid.NewGuid().ToString("N"));

    public RunLogUiTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public async Task RunService_WritesLog_AndReportsFile()
    {
        using var svc = new ScriptRunService(new FixedDeviceProvider(new FakeTransport()));
        var r = svc.Start(new RunRequest(C + "log \"a\"\nlog \"b\"", Transport: TransportMode.Simulated,
            Log: new RunLogRequest(new RunLogSettings { Path = _dir }, "demo")));
        Assert.True(r.Started);
        Assert.Null(r.LogError);
        await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.StartsWith(Path.Combine(_dir, "demo_"), r.LogFile);
        var text = File.ReadAllText(r.LogFile!);
        Assert.Contains("INFO   開始執行 demo（模擬裝置）", text);
        Assert.Contains("LOG    L2  a", text);
        Assert.Contains("LOG    L3  b", text);
        Assert.Contains("INFO   完成", text);
    }

    [Fact]
    public async Task RunService_UnwritableLog_StillRuns()
    {
        var blocker = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocker, "");
        var device = new FakeTransport();
        using var svc = new ScriptRunService(new FixedDeviceProvider(device));
        var r = svc.Start(new RunRequest(C + "hr[0] = 7", Log: new RunLogRequest(new RunLogSettings { Path = Path.Combine(blocker, "logs") }, "x")));
        Assert.True(r.Started);
        Assert.Null(r.LogFile);
        Assert.Contains("無法寫入 log", r.LogError);
        await svc.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(7, device.HoldingRegisters[0]);
    }

    [Fact]
    public Task Vm_LogSettings_LoadAndPersist() => OnDispatcher(s =>
    {
        var settings = new FakeSettings(new AppSettings { WriteLogFile = true, LogIncludesPackets = true });
        var vm = VmFixture.Create(s, settings: settings).Vm;
        Assert.True(vm.WriteLogFile);
        Assert.True(vm.LogIncludesPackets);
        Assert.Equal(0, settings.UpdateCount);                 // 讀入設定時不回寫
        Assert.True(vm.CanChangeLogPackets);

        vm.WriteLogFile = false;
        Assert.False(settings.Current.WriteLogFile);
        Assert.False(vm.CanChangeLogPackets);                  // 不寫 log 時「含封包」不能改
        vm.LogIncludesPackets = false;
        Assert.False(settings.Current.LogIncludesPackets);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Vm_Run_ShowsLogFile_AndExportsOutput() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s, settings: new FakeSettings(new AppSettings { WriteLogFile = true }));
        var vm = f.Vm;
        vm.LogDirectory = _dir;
        vm.Editor.Load(C + "log \"hello\"");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Output.Entries.Any(e => e.Message == "完成"));
        await WaitUntil(() => vm.RunState == RunState.Idle);

        var info = vm.Output.Entries.First(e => e.Message.StartsWith("log 檔："));
        var file = info.Message["log 檔：".Length..];
        Assert.StartsWith(Path.Combine(_dir, "untitled_"), file);   // 未存檔的 script
        Assert.Contains("LOG    L2  hello", File.ReadAllText(file));

        var export = Path.Combine(_dir, "export.log");
        f.Dialogs.ExportPath = export;
        await vm.ExportOutputCommand.ExecuteAsync(null);
        var lines = File.ReadAllLines(export);
        Assert.Contains(lines, l => l.Contains("L2") && l.EndsWith("hello"));
        Assert.Contains(lines, l => l.EndsWith("完成"));
        Assert.Contains("已匯出", vm.StatusText);

        await vm.OpenLogFolderCommand.ExecuteAsync(null);
        Assert.Equal(new[] { _dir }, f.Dialogs.OpenedFolders);
    });

    [Fact]
    public Task Vm_UnwritableLog_WarnsOnce_AndRuns() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s, settings: new FakeSettings(new AppSettings { WriteLogFile = true }));
        var vm = f.Vm;
        var blocker = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocker, "");
        vm.LogDirectory = Path.Combine(blocker, "logs");
        vm.Editor.Load(C + "hr[0] = 3");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Output.Entries.Any(e => e.Message == "完成"));
        var warn = Assert.Single(vm.Output.Entries, e => e.Kind == OutputKind.Warning);
        Assert.Contains("這次執行不寫 log 檔", warn.Message);
        Assert.Equal(3, f.Transports.Device.HoldingRegisters[0]);
    });

    [Fact]
    public Task Vm_LogDisabled_WritesNothing() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);                            // FakeSettings 預設不寫 log
        f.Vm.LogDirectory = _dir;
        f.Vm.Editor.Load(C + "log \"x\"");
        await f.Vm.RunCommand.Execute();
        await WaitUntil(() => f.Vm.Output.Entries.Any(e => e.Message == "完成"));
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.DoesNotContain(f.Vm.Output.Entries, e => e.Message.StartsWith("log 檔"));
    });

    [Fact]
    public void AppSettings_DefaultNextToExecutable_AndOldFileGetsLogDefaults()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "settings.json"), AppSettingsService.DefaultPath);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "logs"), RunLogSettings.DefaultDirectory);

        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ \"Theme\": \"Dark\" }");     // 舊版設定檔沒有 log 欄位
        var s = new AppSettingsService(path);
        Assert.Equal(AppThemeMode.Dark, s.Current.Theme);
        Assert.True(s.Current.WriteLogFile);
        Assert.False(s.Current.LogIncludesPackets);
        s.Update(x => x with { LogIncludesPackets = true });
        Assert.True(new AppSettingsService(path).Current.LogIncludesPackets);
    }
}
