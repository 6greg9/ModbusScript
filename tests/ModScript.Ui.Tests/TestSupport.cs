using System.Reactive.Concurrency;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Tests;

internal static class TestSupport
{
    public static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static SourceSpan L(int line) => new(line, 1, line, 2);

    public static DateTimeOffset At(int ms) => T0.AddMilliseconds(ms);

    /// <summary>在有 Dispatcher 的 STA 執行緒上跑測試（ViewModel、TextDocument 需要 UI 執行緒）。</summary>
    public static void OnDispatcher(Func<AppSchedulers, Task> test, int timeoutMs = 30_000)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var ctx = new DispatcherSynchronizationContext(dispatcher);
            SynchronizationContext.SetSynchronizationContext(ctx);
            var schedulers = new AppSchedulers(new SynchronizationContextScheduler(ctx), TaskPoolScheduler.Default);
            var frame = new DispatcherFrame();
            Task task;
            try { task = test(schedulers); }
            catch (Exception ex) { task = Task.FromException(ex); }
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(timeoutMs), DispatcherPriority.Send,
                (_, _) => frame.Continue = false, dispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            if (!task.IsCompleted) error = ExceptionDispatchInfo.Capture(new TimeoutException("測試逾時"));
            else if (task.IsFaulted) error = ExceptionDispatchInfo.Capture(task.Exception!.InnerException!);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    public static async Task WaitUntil(Func<bool> cond, int timeoutMs = 10_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("條件未在時間內成立");
            await Task.Delay(10);
        }
    }
}

/// <summary>模擬裝置固定使用同一個 FakeTransport，方便測試檢查裝置狀態。</summary>
internal sealed class FixedDeviceProvider(FakeTransport device) : ITransportProvider
{
    public FakeTransport Device { get; } = device;
    public FakeTransport? SimulatedDevice => Device;
    public int DeviceRequests { get; private set; }

    public ITransportFactory Get(TransportMode mode)
    {
        if (mode == TransportMode.Device) DeviceRequests++;
        return new DelegateTransportFactory(_ => Device);
    }
}

internal sealed class FakeDialogs : IDialogService
{
    public string? OpenPath { get; set; }
    public string? SavePath { get; set; }
    public SaveChoice SaveChoice { get; set; } = SaveChoice.Discard;
    public bool ConfirmResult { get; set; } = true;
    public List<string> Errors { get; } = new();
    public int AskSaveCount { get; private set; }

    public string? PickOpenFile() => OpenPath;
    public string? PickSaveFile(string? currentPath) => SavePath;
    public SaveChoice AskSaveChanges(string documentName) { AskSaveCount++; return SaveChoice; }
    public bool Confirm(string message) => ConfirmResult;
    public string? ExportPath { get; set; }
    public List<string> OpenedFolders { get; } = new();
    public string? PickExportFile(string defaultFileName) => ExportPath;
    public void OpenFolder(string path) => OpenedFolders.Add(path);
    public void ShowError(string message) => Errors.Add(message);
}

/// <summary>記憶體內的偏好設定。預設不寫 log 檔，避免一般測試在測試資料夾留下檔案。</summary>
internal sealed class FakeSettings(AppSettings? initial = null) : IAppSettingsService
{
    public AppSettings Current { get; private set; } = initial ?? new AppSettings { WriteLogFile = false };
    public int UpdateCount { get; private set; }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        Current = change(Current);
        UpdateCount++;
    }
}

internal sealed class VmFixture
{
    public required MainViewModel Vm { get; init; }
    public required ScriptRunService Run { get; init; }
    public required FixedDeviceProvider Transports { get; init; }
    public required FakeDialogs Dialogs { get; init; }

    public static VmFixture Create(AppSchedulers s, FakeTransport? device = null, FakeSettings? settings = null)
    {
        var transports = new FixedDeviceProvider(device ?? new FakeTransport());
        var run = new ScriptRunService(transports);
        var dialogs = new FakeDialogs();
        var editor = new EditorViewModel(new ScriptCheckService(), s);
        var vm = new MainViewModel(run, new ScriptFileService(), dialogs, s, editor,
            new PacketsViewModel(editor), new OutputViewModel(editor), new ProblemsViewModel(editor), new FakeTheme(), settings ?? new FakeSettings())
        {
            UseSimulator = true,
        };
        return new VmFixture { Vm = vm, Run = run, Transports = transports, Dialogs = dialogs };
    }

    public static bool CanExecute(System.Windows.Input.ICommand c) => c.CanExecute(null);
}

internal static class Events
{
    public static ScriptStarted Started(int ms = 0) => new(TestSupport.At(ms));
    public static LineEntered Enter(int line, params int[] iters) => new(TestSupport.At(0), TestSupport.L(line), iters);
    public static LineExited Exit(int line, LineResult r = LineResult.Ok) => new(TestSupport.At(0), TestSupport.L(line), r);
    public static FrameSent Tx(int line, int ms, params byte[] b) => new(TestSupport.At(ms), TestSupport.L(line), b);
    public static FrameReceived Rx(int line, int ms, params byte[] b) => new(TestSupport.At(ms), TestSupport.L(line), b, TimeSpan.FromMilliseconds(3));
    public static LineWaiting Wait(int line, int poll, string last) => new(TestSupport.At(0), TestSupport.L(line), poll, last);
}

internal sealed class FakeTheme : IThemeService
{
    public AppThemeMode Mode { get; private set; } = AppThemeMode.System;
    public bool SystemIsDark { get; set; }
    public bool IsDark => Mode == AppThemeMode.Dark || (Mode == AppThemeMode.System && SystemIsDark);
    public event EventHandler? Changed;

    public void SetMode(AppThemeMode mode)
    {
        Mode = mode;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
