using System.IO;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views;

namespace ModScript.Ui;

/// <summary>
/// 組裝（composition root）。用法：
///   ModScript.Ui.exe [script.mbs]
///   ModScript.Ui.exe --snapshot out.png [--open script.mbs] [--sim] [--run|--step] [--break N]... [--after ms] [--size WxH] [--theme light|dark|system]
/// --snapshot 會把視窗畫成 PNG 後結束（用來檢查版面）。
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _services;

    /// <param name="settingsPath">偏好檔位置；null 為執行檔目錄下的 settings.json（snapshot 模式用暫存檔，不動使用者設定）。</param>
    public static ServiceProvider BuildServices(Dispatcher dispatcher, string? settingsPath = null)
    {
        var services = new ServiceCollection();
        var ui = new SynchronizationContextScheduler(new DispatcherSynchronizationContext(dispatcher));
        services.AddSingleton(new AppSchedulers(ui, TaskPoolScheduler.Default));

        // service 層（Core，無 WPF 依賴）
        services.AddSingleton<IAppSettingsService>(_ => new AppSettingsService(settingsPath));
        services.AddSingleton<ITransportProvider, TransportProvider>();
        services.AddSingleton<IScriptRunService>(sp => new ScriptRunService(sp.GetRequiredService<ITransportProvider>()));
        services.AddSingleton<IScriptCheckService, ScriptCheckService>();
        services.AddSingleton<IScriptFileService, ScriptFileService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<IThemeService>(sp => sp.GetRequiredService<ThemeService>());

        // ViewModel
        services.AddSingleton<EditorViewModel>();
        services.AddSingleton(sp => new PacketsViewModel(sp.GetRequiredService<EditorViewModel>()));
        services.AddSingleton(sp => new OutputViewModel(sp.GetRequiredService<EditorViewModel>()));
        services.AddSingleton<ProblemsViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var opts = SnapshotOptions.Parse(e.Args);
        _services = BuildServices(Dispatcher,
            opts.Snapshot is null ? null : Path.Combine(Path.GetTempPath(), $"modscript-snapshot-{Environment.ProcessId}.json"));

        var theme = _services.GetRequiredService<ThemeService>();
        if (opts.Theme is { } t) theme.SetMode(t);
        theme.Apply();
        var window = _services.GetRequiredService<MainWindow>();
        window.SourceInitialized += (_, _) => theme.ApplyTitleBar(window);
        var vm = _services.GetRequiredService<MainViewModel>();

        if (opts.Snapshot is null)
        {
            MainWindow = window;
            window.Show();
            if (opts.Open is not null) await vm.OpenFileAsync(opts.Open);
            return;
        }

        await RunSnapshot(window, vm, opts);
    }

    private async Task RunSnapshot(MainWindow window, MainViewModel vm, SnapshotOptions opts)
    {
        vm.WriteLogFile = false;   // 版面檢查不留下 log 檔（設定存在暫存檔，不影響使用者）
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        window.ShowInTaskbar = false;
        window.Width = opts.Width;
        window.Height = opts.Height;
        MainWindow = window;
        window.Show();
        try
        {
            if (opts.Open is not null) await vm.OpenFileAsync(opts.Open);
            vm.UseSimulator = opts.Simulator;
            foreach (var line in opts.Breakpoints) vm.Editor.ToggleBreakpoint(line);
            await Task.Delay(500);   // 等即時檢查（400ms 節流）
            if (opts.Run) await vm.RunCommand.Execute();
            if (opts.Step) await vm.StepCommand.Execute();
            await Task.Delay(opts.AfterMs);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var content = (FrameworkElement)window.Content;
            var dpi = VisualTreeHelper.GetDpi(window);
            var bmp = new RenderTargetBitmap(
                (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
                dc.DrawRectangle(window.Background, null, bounds);   // 內容本身沒有背景，先畫視窗背景
                dc.DrawRectangle(new VisualBrush(content), null, bounds);
            }
            bmp.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(opts.Snapshot!))!);
            await using (var fs = File.Create(opts.Snapshot!)) encoder.Save(fs);
        }
        finally
        {
            await _services!.GetRequiredService<IScriptRunService>().StopAndWaitAsync();
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }

    private sealed record SnapshotOptions(string? Snapshot, string? Open, bool Simulator, bool Run, bool Step,
        IReadOnlyList<int> Breakpoints, int AfterMs, int Width, int Height, AppThemeMode? Theme)
    {
        public static SnapshotOptions Parse(string[] args)
        {
            string? snapshot = null, open = null;
            bool sim = false, run = false, step = false;
            var bps = new List<int>();
            int after = 1500, w = 1440, h = 900;
            AppThemeMode? theme = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--snapshot": snapshot = args[++i]; break;
                    case "--open": open = args[++i]; break;
                    case "--sim": sim = true; break;
                    case "--theme": theme = Enum.Parse<AppThemeMode>(args[++i], ignoreCase: true); break;
                    case "--run": run = true; break;
                    case "--step": step = true; break;
                    case "--break": bps.Add(int.Parse(args[++i])); break;
                    case "--after": after = int.Parse(args[++i]); break;
                    case "--size":
                        var p = args[++i].Split('x');
                        (w, h) = (int.Parse(p[0]), int.Parse(p[1]));
                        break;
                    default:
                        if (!args[i].StartsWith("--")) open = args[i];
                        break;
                }
            }
            return new SnapshotOptions(snapshot, open, sim, run, step, bps, after, w, h, theme);
        }
    }
}
