using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using ModScript.Ui.Core.Services;

namespace ModScript.Ui.Infrastructure;

/// <summary>主題切換（ViewModel 只看到這個介面，不碰 WPF 資源）。</summary>
public interface IThemeService
{
    AppThemeMode Mode { get; }

    /// <summary>實際套用的是否為深色（Mode = System 時依 Windows 設定）。</summary>
    bool IsDark { get; }

    void SetMode(AppThemeMode mode);

    event EventHandler? Changed;
}

/// <summary>
/// 換掉 Application 的色彩字典（MergedDictionaries[0]），並設定視窗標題列的深色模式。
/// Mode = System 時跟隨 Windows「應用程式模式」設定，系統切換時即時跟著變。
/// </summary>
public sealed class ThemeService : IThemeService, IDisposable
{
    private static readonly Uri LightUri = new("pack://application:,,,/ModScript.Ui;component/Themes/Colors.Light.xaml");
    private static readonly Uri DarkUri = new("pack://application:,,,/ModScript.Ui;component/Themes/Colors.Dark.xaml");

    private readonly IAppSettingsService _settings;
    private readonly Func<bool> _systemIsDark;
    private bool? _appliedDark;

    public ThemeService(IAppSettingsService settings) : this(settings, ReadSystemIsDark) { }

    internal ThemeService(IAppSettingsService settings, Func<bool> systemIsDark)
    {
        _settings = settings;
        _systemIsDark = systemIsDark;
        Mode = settings.Current.Theme;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public AppThemeMode Mode { get; private set; }

    public bool IsDark => Mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => _systemIsDark(),
    };

    public event EventHandler? Changed;

    public void SetMode(AppThemeMode mode)
    {
        if (mode == Mode) return;
        Mode = mode;
        _settings.Update(s => s with { Theme = mode });
        Apply();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>套用目前主題（啟動時呼叫一次）。</summary>
    public void Apply()
    {
        var dark = IsDark;
        if (Application.Current is { } app && _appliedDark != dark)
        {
            var dict = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
            var merged = app.Resources.MergedDictionaries;
            if (merged.Count > 0 && IsColorDictionary(merged[0])) merged[0] = dict;
            else merged.Insert(0, dict);
            _appliedDark = dark;
        }
        if (Application.Current is { } a)
            foreach (Window w in a.Windows) ApplyTitleBar(w);
    }

    private static bool IsColorDictionary(ResourceDictionary d) =>
        d.Source is { } s && s.OriginalString.Contains("Themes/Colors.", StringComparison.Ordinal);

    /// <summary>讓 Windows 10/11 的標題列跟著深色 / 淺色。</summary>
    public void ApplyTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int value = IsDark ? 1 : 0;
        // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE（Windows 10 20H1 起）；舊版為 19
        if (DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Mode != AppThemeMode.System || e.Category != UserPreferenceCategory.General) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_appliedDark == IsDark) return;
            Apply();
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
}
