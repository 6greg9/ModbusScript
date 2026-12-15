using System.Reactive.Concurrency;
using System.Windows.Input;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;

[assembly: AvaloniaTestApplication(typeof(ModScript.Ui.Tests.HeadlessApp))]

namespace ModScript.Ui.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

internal static class TestSupport
{
    public static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static SourceSpan L(int line) => new(line, 1, line, 2);

    public static DateTimeOffset At(int ms) => T0.AddMilliseconds(ms);

    /// <summary>在 Avalonia Headless 的 UI 執行緒上跑測試。</summary>
    public static async Task OnDispatcher(Func<AppSchedulers, Task> test, int timeoutMs = 30_000)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(TestSupport).Assembly);
        await session.Dispatch(async () =>
        {
            var ui = new SynchronizationContextScheduler(new AvaloniaSynchronizationContext());
            await test(new AppSchedulers(ui, TaskPoolScheduler.Default)).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// 依名稱在視覺樹裡找控制項，等到出現為止。面板放在 Dock 的範本裡，各自有名稱範圍，
    /// 而且 Dock 會延後建立內容，所以不能在 Show() 後直接用 window.FindControl（Dock 試用）。
    /// </summary>
    public static async Task<T> Find<T>(Visual root, string name) where T : Avalonia.Controls.Control
    {
        T? found = null;
        await WaitUntil(() => (found = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)
            .OfType<T>().FirstOrDefault(c => c.Name == name)) is not null);
        return found!;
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
    public SimulatedNetwork? Simulation => null;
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

    public Task<string?> PickOpenFileAsync() => Task.FromResult(OpenPath);
    public Task<string?> PickSaveFileAsync(string? currentPath) => Task.FromResult(SavePath);
    public Task<SaveChoice> AskSaveChangesAsync(string documentName) { AskSaveCount++; return Task.FromResult(SaveChoice); }
    public Task<bool> ConfirmAsync(string message) => Task.FromResult(ConfirmResult);
    public string? ExportPath { get; set; }
    public List<string> OpenedFolders { get; } = new();
    public Task<string?> PickExportFileAsync(string defaultFileName) => Task.FromResult(ExportPath);
    public Task OpenFolderAsync(string path) { OpenedFolders.Add(path); return Task.CompletedTask; }
    public Task ShowErrorAsync(string message) { Errors.Add(message); return Task.CompletedTask; }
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

    public static bool CanExecute(ICommand c) => c.CanExecute(null);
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
