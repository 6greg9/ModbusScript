using System.Text.Json;

namespace ModScript.Ui.Core.Services;

/// <summary>主題偏好：跟隨系統、淺色、深色。</summary>
public enum AppThemeMode { System, Light, Dark }

/// <summary>使用者偏好（存成 JSON）。</summary>
public sealed record AppSettings
{
    public AppThemeMode Theme { get; init; } = AppThemeMode.System;
}

public interface IAppSettingsService
{
    AppSettings Current { get; }
    void Update(Func<AppSettings, AppSettings> change);
}

/// <summary>
/// 讀寫 %AppData%\ModScript\settings.json。檔案不存在或損毀時使用預設值，
/// 寫入失敗不影響程式（偏好只是方便，不是必要狀態）。
/// </summary>
public sealed class AppSettingsService : IAppSettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly object _gate = new();

    public AppSettingsService(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModScript", "settings.json");
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public string FilePath => _path;

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AppSettings();
    }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        lock (_gate)
        {
            Current = change(Current);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, JsonSerializer.Serialize(Current, Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
