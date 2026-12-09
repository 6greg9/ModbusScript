using Avalonia;
using Avalonia.Styling;
using ModScript.Ui.Core.Services;

namespace ModScript.Ui.Infrastructure;

/// <summary>提供主題切換及實際套用的色彩模式。</summary>
public interface IThemeService
{
    AppThemeMode Mode { get; }
    bool IsDark { get; }
    void SetMode(AppThemeMode mode);
    event EventHandler? Changed;
}

public sealed class ThemeService : IThemeService, IDisposable
{
    private readonly IAppSettingsService _settings;
    private readonly Application _app;
    private bool _disposed;

    public ThemeService(IAppSettingsService settings, Application app)
    {
        _settings = settings;
        _app = app;
        Mode = settings.Current.Theme;
        Apply();
        _app.ActualThemeVariantChanged += OnThemeChanged;
    }

    public AppThemeMode Mode { get; private set; }
    public bool IsDark => _app.ActualThemeVariant == ThemeVariant.Dark;
    public event EventHandler? Changed;

    public void SetMode(AppThemeMode mode)
    {
        if (mode == Mode) return;
        var wasDark = IsDark;
        Mode = mode;
        _settings.Update(s => s with { Theme = mode });
        Apply();
        // 模式變更後可能仍是相同配色，例如從系統淺色切為固定淺色。
        if (wasDark == IsDark) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Apply() => _app.RequestedThemeVariant = Mode switch
    {
        AppThemeMode.Dark => ThemeVariant.Dark,
        AppThemeMode.Light => ThemeVariant.Light,
        _ => ThemeVariant.Default,
    };

    private void OnThemeChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _app.ActualThemeVariantChanged -= OnThemeChanged;
    }
}
