using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace ModScript.Runtime.Logging;

/// <summary>log 檔的設定（D-046）。</summary>
public sealed record RunLogSettings
{
    /// <summary>檔案（*.log）或資料夾；null 為執行檔目錄下的 logs\。</summary>
    public string? Path { get; init; }

    /// <summary>加上封包、wait 輪詢與 retry。</summary>
    public bool Trace { get; init; }

    /// <summary>超過這個大小就換新檔。</summary>
    public long MaxFileBytes { get; init; } = 10 * 1024 * 1024;

    /// <summary>資料夾中超過這個時間沒更新的 log 檔會在下次執行時刪除。</summary>
    public TimeSpan KeepFor { get; init; } = TimeSpan.FromDays(30);

    /// <summary>執行檔目錄下的 logs\（不依賴 Windows 環境變數）。</summary>
    public static string DefaultDirectory => System.IO.Path.Combine(AppContext.BaseDirectory, "logs");
}

/// <summary>
/// 把一次執行的事件寫進 log 檔（D-046）。以 NLog 寫檔：每筆 flush、超過大小或跨日換新檔。
/// 使用獨立的 LogFactory，不碰 NLog 的全域設定（GUI、CLI、並行的測試互不影響）。
/// 寫檔中途的錯誤由 NLog 吞掉，不會影響 script；建立時（<see cref="Create"/>）先試寫，寫不進去就丟 IOException。
/// </summary>
public sealed class RunLogWriter : IDisposable
{
    /// <summary>ModScript 產生的 log 檔名：名稱_yyyyMMdd-HHmmss[_n][_nn].log（清理舊檔只動這種檔名）。</summary>
    private static readonly Regex OwnFileName = new(@"^.+_\d{8}-\d{6}(_\d+)*\.log$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly LogFactory _factory;
    private readonly Logger _logger;
    private readonly RunLogFormatter _formatter;
    private bool _disposed;

    private RunLogWriter(string filePath, RunLogSettings settings, RunLogFormatter formatter)
    {
        FilePath = filePath;
        _formatter = formatter;
        _factory = new LogFactory { ThrowExceptions = false };
        var config = new LoggingConfiguration(_factory);
        var target = new FileTarget("run")
        {
            FileName = filePath,
            Layout = "${message}",
            Encoding = new UTF8Encoding(false),
            WriteBom = false,
            LineEnding = LineEndingMode.CRLF,
            ArchiveAboveSize = settings.MaxFileBytes,
            ArchiveEvery = FileArchivePeriod.Day,
            AutoFlush = true,
            KeepFileOpen = true,
            CreateDirs = true,
        };
        config.AddRuleForAllLevels(target);
        _factory.Configuration = config;
        _logger = _factory.GetLogger("ModScript.Run");
    }

    /// <summary>這次執行的 log 檔（換新檔時，之後的檔案在同一個資料夾、同名加上序號）。</summary>
    public string FilePath { get; }

    /// <summary>
    /// 建立這次執行的 log 檔。資料夾模式下先刪除過期的 ModScript log 檔。
    /// 建不出資料夾或寫不進去時丟 <see cref="IOException"/>（訊息含路徑）。
    /// </summary>
    public static RunLogWriter Create(RunLogSettings settings, string scriptName, bool simulated, DateTime? now = null)
    {
        var time = now ?? DateTime.Now;
        var target = settings.Path ?? RunLogSettings.DefaultDirectory;
        bool isFile = target.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
        string path;
        try
        {
            if (isFile)
            {
                path = System.IO.Path.GetFullPath(target);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            }
            else
            {
                var dir = System.IO.Path.GetFullPath(target);
                Directory.CreateDirectory(dir);
                DeleteExpired(dir, settings.KeepFor, time);
                path = UniqueName(dir, scriptName, time);
            }
            // 先試寫：NLog 會吞掉寫檔錯誤，所以在這裡把「寫不進去」變成可以提醒使用者的例外
            using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new IOException($"無法寫入 log（{target}）：{ex.Message}", ex);
        }
        return new RunLogWriter(path, settings, new RunLogFormatter(scriptName, simulated, settings.Trace));
    }

    public void Write(ExecEvent e)
    {
        if (_disposed) return;
        foreach (var line in _formatter.Format(e))
            _logger.Log(new LogEventInfo(NLog.LogLevel.Info, _logger.Name, line));   // 沒有參數：內容不會被當成 message template
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _factory.Shutdown();   // flush 並關檔
        _factory.Dispose();
    }

    private static string UniqueName(string dir, string scriptName, DateTime time)
    {
        var name = Sanitize(scriptName);
        var stamp = time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = System.IO.Path.Combine(dir, $"{name}_{stamp}.log");
        for (int n = 2; File.Exists(path); n++)
            path = System.IO.Path.Combine(dir, $"{name}_{stamp}_{n}.log");
        return path;
    }

    private static string Sanitize(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "untitled" : s;
    }

    /// <summary>刪除資料夾中超過期限的 ModScript log 檔；只動符合 ModScript 檔名的 .log，刪不掉就略過。</summary>
    public static void DeleteExpired(string dir, TimeSpan keepFor, DateTime now)
    {
        if (keepFor <= TimeSpan.Zero) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.log"))
        {
            try
            {
                if (OwnFileName.IsMatch(System.IO.Path.GetFileName(f)) && File.GetLastWriteTime(f) < now - keepFor)
                    File.Delete(f);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
