using System.Text.Json;

namespace ModScript.Ui.Core.Services;

/// <summary>主題偏好：跟隨系統、淺色、深色。</summary>
public enum AppThemeMode { System, Light, Dark }

/// <summary>使用者偏好（存成 JSON）。</summary>
public sealed record AppSettings
{
    public AppThemeMode Theme { get; init; } = AppThemeMode.System;

    /// <summary>執行時寫入 log 檔（D-046，預設開啟）。</summary>
    public bool WriteLogFile { get; init; } = true;

    /// <summary>log 檔包含封包與 wait 輪詢（預設關閉）。</summary>
    public bool LogIncludesPackets { get; init; }

    /// <summary>執行時編輯器自動捲動到目前執行的行（預設開啟）。</summary>
    public bool FollowExecution { get; init; } = true;

    /// <summary>編輯器用綠色標示已執行完成的行（預設開啟）。</summary>
    public bool ShowDoneLines { get; init; } = true;
}

public interface IAppSettingsService
{
    AppSettings Current { get; }
    void Update(Func<AppSettings, AppSettings> change);
}

/// <summary>
/// 讀寫執行檔目錄下的 settings.json（不依賴 Windows 環境變數，見 D-046）。檔案不存在或損毀時使用預設值，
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
        _path = path ?? DefaultPath;
        Current = Load();
    }

    /// <summary>執行檔目錄下的 settings.json。</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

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
