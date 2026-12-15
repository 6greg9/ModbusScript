using System.IO;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views;

namespace ModScript.Ui;

/// <summary>
/// 組裝（composition root）。用法：
///   ModScript.Ui.exe [script.mbs]
///   ModScript.Ui.exe --snapshot out.png [--open script.mbs] [--sim] [--run|--step] [--break N]... [--after ms] [--size WxH] [--theme light|dark|system] [--tab output|packets|problems]
/// --snapshot 會把視窗畫成 PNG 後結束（用來檢查版面）。
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _services;

    /// <param name="settingsPath">偏好檔位置；null 為執行檔目錄下的 settings.json（snapshot 模式用暫存檔，不動使用者設定）。</param>
    private ServiceProvider BuildServices(IClassicDesktopStyleApplicationLifetime desktop, string? settingsPath)
    {
        var services = new ServiceCollection();
        var ui = new SynchronizationContextScheduler(new AvaloniaSynchronizationContext());
        services.AddSingleton(new AppSchedulers(ui, TaskPoolScheduler.Default));

        // service 層
        services.AddSingleton<IAppSettingsService>(_ => new AppSettingsService(settingsPath));
        services.AddSingleton<ITransportProvider, TransportProvider>();
        services.AddSingleton<IScriptRunService>(sp => new ScriptRunService(sp.GetRequiredService<ITransportProvider>()));
        services.AddSingleton<IScriptCheckService, ScriptCheckService>();
        services.AddSingleton<IScriptFileService, ScriptFileService>();
        services.AddSingleton<IDialogService>(_ => new DialogService(() => desktop.MainWindow));
        services.AddSingleton<Application>(this);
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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var opts = SnapshotOptions.Parse(desktop.Args ?? []);
            var settingsPath = opts.Snapshot is null ? null
                : Path.Combine(Path.GetTempPath(), $"modscript-snapshot-{Guid.NewGuid():N}.json");
            _services = BuildServices(desktop, settingsPath);
            var theme = _services.GetRequiredService<ThemeService>();
            if (opts.Theme is { } mode) theme.SetMode(mode);

            var window = _services.GetRequiredService<MainWindow>();
            var vm = _services.GetRequiredService<MainViewModel>();
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.Exit += (_, _) =>
            {
                _services.Dispose();
                if (settingsPath is not null) File.Delete(settingsPath);
            };

            if (opts.Snapshot is not null)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = new PixelPoint(-30000, -30000);
                window.ShowInTaskbar = false;
                window.Width = opts.Width;
                window.Height = opts.Height;
            }
            window.Opened += async (_, _) =>
            {
                if (opts.Snapshot is not null) await RunSnapshot(desktop, window, vm, opts);
                else if (opts.Open is not null) await vm.OpenFileAsync(opts.Open);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunSnapshot(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
        MainViewModel vm, SnapshotOptions opts)
    {
        var exitCode = 0;
        try
        {
            vm.WriteLogFile = false;
            if (opts.Open is not null) await vm.OpenFileAsync(opts.Open, showError: false);
            vm.UseSimulator = opts.Simulator;
            foreach (var line in opts.Breakpoints) vm.Editor.ToggleBreakpoint(line);
            await Task.Delay(500);   // 等即時檢查（400ms 節流）
            if (opts.Run) await vm.RunCommand.Execute();
            if (opts.Step) await vm.StepCommand.Execute();
            await Task.Delay(opts.AfterMs);
            if (opts.Tab is { } tab)
            {
                vm.SelectedBottomTab = tab;
                await Task.Delay(300);   // Dock 延後建立面板，面板掛上後才捲到最新一筆（D-054）
            }
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();

            var content = (Control)window.Content!;
            var scaling = window.RenderScaling;
            var pixels = PixelSize.FromSizeWithDpi(content.Bounds.Size, 96 * scaling);
            using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scaling, 96 * scaling));
            bitmap.Render(content);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(opts.Snapshot!))!);
            bitmap.Save(opts.Snapshot!, PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            exitCode = 1;
        }
        finally
        {
            await _services!.GetRequiredService<IScriptRunService>().StopAndWaitAsync();
            desktop.Shutdown(exitCode);
        }
    }

    private sealed record SnapshotOptions(string? Snapshot, string? Open, bool Simulator, bool Run, bool Step,
        IReadOnlyList<int> Breakpoints, int AfterMs, int Width, int Height, AppThemeMode? Theme, int? Tab)
    {
        public static SnapshotOptions Parse(string[] args)
        {
            string? snapshot = null, open = null;
            bool sim = false, run = false, step = false;
            var bps = new List<int>();
            int after = 1500, w = 1440, h = 900;
            AppThemeMode? theme = null;
            int? tab = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--snapshot": snapshot = args[++i]; break;
                    case "--open": open = args[++i]; break;
                    case "--sim": sim = true; break;
                    case "--theme": theme = Enum.Parse<AppThemeMode>(args[++i], ignoreCase: true); break;
                    case "--tab":
                        tab = args[++i] switch
                        {
                            "output" => MainViewModel.OutputTab,
                            "packets" => MainViewModel.PacketsTab,
                            "problems" => MainViewModel.ProblemsTab,
                            var t => throw new ArgumentException($"--tab 必須是 output、packets 或 problems，這裡是 {t}"),
                        };
                        break;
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
            return new SnapshotOptions(snapshot, open, sim, run, step, bps, after, w, h, theme, tab);
        }
    }
}
