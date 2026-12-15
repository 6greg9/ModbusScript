using System.Collections.ObjectModel;
using System.Globalization;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;

namespace ModScript.Ui.Core.Models;

public enum OutputKind { Log, Info, Warning, Error }

public sealed record OutputEntry(DateTimeOffset Time, string TimeText, int? Line, string Message, OutputKind Kind)
{
    public string LineText => Line is { } l ? $"L{l}" : "";
}

/// <summary>log 與執行訊息的 ring buffer（預設 10,000 筆）。只在 UI 執行緒使用。</summary>
public sealed class OutputLog
{
    public const int DefaultCapacity = 10_000;
    private DateTimeOffset? _start;

    public OutputLog(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
    public ObservableCollection<OutputEntry> Entries { get; } = new();
    public long DroppedCount { get; private set; }

    public void Clear()
    {
        Entries.Clear();
        DroppedCount = 0;
    }

    public void Add(OutputKind kind, string message, int? line = null, DateTimeOffset? time = null)
    {
        var t = time ?? DateTimeOffset.Now;
        var rel = _start is { } s ? (t - s).TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "s" : t.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Entries.Add(new OutputEntry(t, rel, line, message, kind));
        while (Entries.Count > Capacity)
        {
            Entries.RemoveAt(0);
            DroppedCount++;
        }
    }

    public void Apply(ExecEvent e)
    {
        switch (e)
        {
            case ScriptStarted s:
                _start = s.Time;
                Add(OutputKind.Info, "開始執行", time: s.Time);
                break;
            case LogEmitted l:
                Add(OutputKind.Log, l.Message, l.Span.StartLine, l.Time);
                break;
            case ErrorCaught c:
                Add(OutputKind.Warning, $"已攔截（第 {c.CatchSpan.StartLine} 行的 catch，類別 {c.Kind.Keyword()}）：{Describe(c.Error)}",
                    c.Error.Span.StartLine, c.Time);
                break;
            case ScriptFinished f:
                switch (f.Status)
                {
                    case FinishStatus.Completed: Add(OutputKind.Info, "完成", time: f.Time); break;
                    case FinishStatus.Stopped: Add(OutputKind.Warning, "已停止", time: f.Time); break;
                    default: Add(OutputKind.Error, $"失敗：{Describe(f.Error)}", f.Error?.Span.StartLine, f.Time); break;
                }
                if (f.Finally is { Status: FinallyStatus.Completed } done)
                {
                    // 成功時也記一筆：跑完後編輯器只留紅行，看不出 finally 有沒有跑（D-033）
                    var ms = Math.Round(done.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                    Add(OutputKind.Info, $"finally 完成（{ms} ms）", time: f.Time);
                }
                else if (f.Finally is { } fin)
                {
                    var what = fin.Status == FinallyStatus.TimedOut ? "finally 逾時" : "finally 失敗";
                    Add(OutputKind.Error, $"{what}：{Describe(fin.Error)}", fin.Error?.Span.StartLine, f.Time);
                }
                _start = null;
                break;
        }
    }

    public static string Describe(Diagnostic? d) => d is null ? "" : $"{d.Code} {d.Message}{ModScript.Runtime.Logging.RunLogFormatter.CallPathSuffix(d)}";

    /// <summary>匯出用的文字：每筆一行（時間、行號、訊息），CRLF。</summary>
    public string ToText() => ToText(Entries);

    /// <summary>匯出與複製用的文字：每筆一行「時間  行號  訊息」，多行訊息縮排對齊；換行用 CRLF。</summary>
    public static string ToText(IEnumerable<OutputEntry> entries)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var e in entries)
        {
            sb.Append(e.TimeText).Append("  ").Append(e.LineText.PadRight(6)).Append(e.Message.Replace("\n", "\r\n" + new string(' ', e.TimeText.Length + 8)));
            sb.Append("\r\n");
        }
        return sb.ToString();
    }
}
