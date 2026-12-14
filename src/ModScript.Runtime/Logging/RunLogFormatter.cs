using System.Globalization;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime.Logging;

/// <summary>
/// 把執行事件轉成 log 檔的文字行（D-046）：絕對時間 + 等級 + 行號 + 訊息。
/// 內容與 GUI 輸出面板相同；<paramref name="trace"/> 時另外加上封包、wait 輪詢與 retry。
/// <code>
/// 2026-11-25 14:15:11.237  LOG    L27  陣列 [1, 2, 3, 4]
/// 2026-11-25 14:15:12.410  WARN   L76  已攔截（第 78 行的 catch，類別 check）：MS3002 急停未解除
/// </code>
/// </summary>
public sealed class RunLogFormatter(string scriptName, bool simulated, bool trace)
{
    public const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";
    private DateTimeOffset? _start;

    /// <summary>這個事件要寫的行（不寫時為空）。</summary>
    public IReadOnlyList<string> Format(ExecEvent e)
    {
        switch (e)
        {
            case ScriptStarted s:
                _start = s.Time;
                return [Line(s.Time, "INFO", null, $"開始執行 {scriptName}{(simulated ? "（模擬裝置）" : "")}")];

            case LogEmitted l:
                return [Line(l.Time, "LOG", l.Span.StartLine, l.Message)];

            case ErrorCaught c:
                return [Line(c.Time, "WARN", c.Error.Span.StartLine,
                    $"已攔截（第 {c.CatchSpan.StartLine} 行的 catch，類別 {c.Kind.Keyword()}）：{Describe(c.Error)}")];

            case ScriptFinished f:
                return Finished(f);

            case FrameSent tx when trace:
                return [Line(tx.Time, "TRACE", tx.Span.StartLine, $"TX {DeviceTag(tx.Device)}{ModbusFrames.ToHex(tx.Bytes)}")];
            case FrameReceived rx when trace:
                return [Line(rx.Time, "TRACE", rx.Span.StartLine,
                    $"RX {DeviceTag(rx.Device)}{ModbusFrames.ToHex(rx.Bytes)}  ({Math.Round(rx.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)} ms)")];
            case LineWaiting w when trace:
                return [Line(w.Time, "TRACE", w.Span.StartLine,
                    $"WAIT #{w.PollCount} {w.LastValue}" + (ValueFormatter.HeldText(w) is { } held ? $"（{held}）" : ""))];
            case TryRetried r when trace:
                return [Line(r.Time, "TRACE", r.TrySpan.StartLine, $"RETRY #{r.Attempt}")];
        }
        return [];
    }

    /// <summary>有名稱的裝置在封包前加上 [名稱]；預設裝置不加，既有的 trace 不變（D-049）。</summary>
    public static string DeviceTag(string? device) => device is null ? "" : $"[{device}] ";

    private List<string> Finished(ScriptFinished f)
    {
        var elapsed = _start is { } s ? $"（{FormatElapsed(f.Time - s)}）" : "";
        var lines = new List<string>
        {
            f.Status switch
            {
                FinishStatus.Completed => Line(f.Time, "INFO", null, $"完成{elapsed}"),
                FinishStatus.Stopped => Line(f.Time, "WARN", null, $"已停止{elapsed}"),
                _ => Line(f.Time, "ERROR", f.Error?.Span.StartLine, $"失敗{elapsed}：{Describe(f.Error)}"),
            },
        };
        switch (f.Finally)
        {
            case { Status: FinallyStatus.Completed } done:
                lines.Add(Line(f.Time, "INFO", null, $"finally 完成（{Math.Round(done.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)} ms）"));
                break;
            case { } fin:
                var what = fin.Status == FinallyStatus.TimedOut ? "finally 逾時" : "finally 失敗";
                lines.Add(Line(f.Time, "ERROR", fin.Error?.Span.StartLine, $"{what}：{Describe(fin.Error)}"));
                break;
        }
        return lines;
    }

    private static string Describe(Diagnostic? d) => d is null ? "" : $"{d.Code} {d.Message}{CallPathSuffix(d)}";

    /// <summary>錯誤發生在副程式內時，附上呼叫路徑（D-051）。</summary>
    public static string CallPathSuffix(Diagnostic d) =>
        d.CallStack.Count == 0 ? "" : $"（呼叫路徑：{CallFrame.Describe(d.CallStack)}）";

    private static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";

    /// <summary>一行：時間、等級（固定寬度）、行號、訊息。訊息內的換行會縮排對齊，維持一筆一行的可讀性。</summary>
    public static string Line(DateTimeOffset time, string level, int? line, string text)
    {
        var prefix = $"{time.LocalDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)}  {level,-7}{(line is { } l and > 0 ? $"L{l}  " : "")}";
        if (!text.Contains('\n')) return prefix + text;
        var pad = new string(' ', prefix.Length);
        return prefix + text.Replace("\r\n", "\n").Replace("\n", "\r\n" + pad);   // log 檔一律 CRLF
    }
}
