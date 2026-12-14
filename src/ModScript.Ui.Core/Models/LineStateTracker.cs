using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;

namespace ModScript.Ui.Core.Models;

/// <summary>編輯器上每一行的執行狀態（SPEC M6：執行中、等待、完成、失敗）。</summary>
public enum LineStatus { None, Running, Waiting, Done, Failed, Stopped }

/// <param name="Held">`wait … for` 的進度（「已成立 6.1s / 10s」）；沒有 for 為 null（D-052）。</param>
public readonly record struct WaitInfo(int PollCount, string LastValue, string? Held = null);

/// <summary>
/// 把執行事件彙整成「每一行目前的狀態」。只在單一執行緒（UI）使用。
/// 迴圈行的迭代次數：由 AST 預先算出每個陳述句外層的迴圈行，
/// 再用 LineEntered.LoopIterations（由外到內）對應回去。
/// </summary>
public sealed class LineStateTracker
{
    private readonly Dictionary<int, LineStatus> _status = new();
    private readonly Dictionary<int, int> _loopCounts = new();
    private readonly Dictionary<int, WaitInfo> _waits = new();
    private readonly Dictionary<int, int[]> _loopChain = new();
    private readonly Dictionary<int, int> _retryCounts = new();

    /// <summary>每次 Apply 改變狀態時遞增，View 用來判斷是否需要重繪。</summary>
    public int Version { get; private set; }

    /// <summary>最近進入的陳述句所在行（結束後為 null）。</summary>
    public int? CurrentLine { get; private set; }

    /// <summary>目前停在的行（Step / Pause / 斷點）。</summary>
    public int? PausedLine { get; private set; }
    public PauseReason? PauseReason { get; private set; }

    /// <summary>停在副程式內時的呼叫路徑（由外到內）；主程式為空（D-051）。</summary>
    public IReadOnlyList<CallFrame> PausedCallStack { get; private set; } = [];

    /// <summary>沒有任何要顯示的執行結果（行狀態、迴圈圈數、wait 資訊、目前 / 暫停位置）。</summary>
    public bool IsEmpty => _status.Count == 0 && _loopCounts.Count == 0 && _waits.Count == 0 && _retryCounts.Count == 0
                           && CurrentLine is null && PausedLine is null;

    public void Reset(ScriptNode? script)
    {
        _status.Clear();
        _loopCounts.Clear();
        _waits.Clear();
        _retryCounts.Clear();
        _loopChain.Clear();
        CurrentLine = null;
        PausedLine = null;
        PauseReason = null;
        PausedCallStack = [];
        if (script is not null)
        {
            Walk(script.Body, []);
            if (script.Finally is { } f) Walk(f.Body.Statements, []);
        }
        Version++;
    }

    private void Walk(IReadOnlyList<Stmt> stmts, int[] chain)
    {
        foreach (var s in stmts)
        {
            _loopChain[s.Span.StartLine] = chain;
            switch (s)
            {
                case IfStmt i:
                    foreach (var b in i.Branches) Walk(b.Body.Statements, chain);
                    if (i.Else is { } e) Walk(e.Statements, chain);
                    break;
                case RepeatStmt r: Walk(r.Body.Statements, [.. chain, s.Span.StartLine]); break;
                case WhileStmt w: Walk(w.Body.Statements, [.. chain, s.Span.StartLine]); break;
                case LoopStmt l: Walk(l.Body.Statements, [.. chain, s.Span.StartLine]); break;
                case TryStmt t:
                    Walk(t.Body.Statements, chain);
                    foreach (var c in t.Catches) Walk(c.Body.Statements, chain);
                    break;
                case SubDecl d:   // 副程式本體的 LoopIterations 從本體自己的迴圈算起（D-051）
                    Walk(d.Body.Statements, []);
                    break;
            }
        }
    }

    public LineStatus StatusOf(int line) => _status.TryGetValue(line, out var s) ? s : LineStatus.None;

    /// <summary>迴圈行目前是第幾圈（1-based）；不是迴圈或還沒跑過為 null。</summary>
    public int? LoopCountOf(int line) => _loopCounts.TryGetValue(line, out var c) ? c : null;

    public WaitInfo? WaitOf(int line) => _waits.TryGetValue(line, out var w) ? w : null;

    /// <summary>try 行目前重試了幾次；沒有重試過為 null（D-044）。</summary>
    public int? RetryCountOf(int line) => _retryCounts.TryGetValue(line, out var c) ? c : null;

    public IReadOnlyDictionary<int, LineStatus> Statuses => _status;
    public IReadOnlyDictionary<int, int> LoopCounts => _loopCounts;

    public void Apply(ExecEvent e)
    {
        switch (e)
        {
            case ScriptStarted:
                _status.Clear();
                _loopCounts.Clear();
                _waits.Clear();
                _retryCounts.Clear();
                break;
            case TryRetried r:
                _retryCounts[r.TrySpan.StartLine] = r.Attempt;
                break;
            case LineEntered l:
            {
                var line = l.Span.StartLine;
                _status[line] = LineStatus.Running;
                CurrentLine = line;
                PausedLine = null;
                PauseReason = null;
                PausedCallStack = [];
                if (_loopChain.TryGetValue(line, out var chain))
                {
                    var n = Math.Min(chain.Length, l.LoopIterations.Count);
                    for (int k = 0; k < n; k++) _loopCounts[chain[k]] = l.LoopIterations[k] + 1;
                }
                break;
            }
            case LineWaiting w:
                _status[w.Span.StartLine] = LineStatus.Waiting;
                _waits[w.Span.StartLine] = new WaitInfo(w.PollCount, w.LastValue, ValueFormatter.HeldText(w));
                break;
            case LineExited x:
                _status[x.Span.StartLine] = x.Result switch
                {
                    LineResult.Ok => LineStatus.Done,
                    LineResult.Failed => LineStatus.Failed,
                    _ => LineStatus.Stopped,
                };
                break;
            case Paused p:
                PausedLine = p.Span.StartLine;
                PauseReason = p.Reason;
                PausedCallStack = p.CallStack ?? [];
                CurrentLine = p.Span.StartLine;
                break;
            case ScriptFinished:
                CurrentLine = null;
                PausedLine = null;
                PauseReason = null;
                PausedCallStack = [];
                // 跑完只留下需要注意的行：失敗（紅）與停止（灰）。完成的綠色、迴圈圈數、wait 資訊都清掉（D-033）
                foreach (var line in _status.Where(kv => kv.Value is not (LineStatus.Failed or LineStatus.Stopped)).Select(kv => kv.Key).ToList())
                    _status.Remove(line);
                _loopCounts.Clear();
                _waits.Clear();
                _retryCounts.Clear();
                break;
            default:
                return;
        }
        Version++;
    }
}
