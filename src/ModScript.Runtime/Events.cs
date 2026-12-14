using System.Runtime.CompilerServices;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime;

public enum LineResult { Ok, Failed, Stopped }
public enum PauseReason { Step, Pause, Breakpoint }
public enum FinishStatus { Completed, Failed, Stopped }
public enum FinallyStatus { Completed, Failed, TimedOut }

/// <summary>finally 區塊的執行結果。錯誤不會覆蓋主程式的結束狀態，另外回報於此。</summary>
public sealed record FinallyResult(FinallyStatus Status, Diagnostic? Error, TimeSpan Elapsed);

public abstract record ExecEvent(DateTimeOffset Time);
public sealed record ScriptStarted(DateTimeOffset Time) : ExecEvent(Time);
/// <summary>
/// 進入一個陳述句。LoopIterations 只列同一層（同一個副程式本體或主程式）的迴圈，由外到內；
/// CallStack 為呼叫路徑，由外到內，主程式為 null 或空（D-051）。
/// </summary>
public sealed record LineEntered(DateTimeOffset Time, SourceSpan Span, IReadOnlyList<int> LoopIterations,
    IReadOnlyList<CallFrame>? CallStack = null) : ExecEvent(Time);
public sealed record LineExited(DateTimeOffset Time, SourceSpan Span, LineResult Result) : ExecEvent(Time);
/// <param name="Held">`wait … for` 時，條件目前已連續成立的時間（不成立為 0）；沒有 for 為 null（D-052）。</param>
/// <param name="HoldFor">`wait … for` 要求的時間；沒有 for 為 null。</param>
public sealed record LineWaiting(DateTimeOffset Time, SourceSpan Span, int PollCount, string LastValue,
    TimeSpan? Held = null, TimeSpan? HoldFor = null) : ExecEvent(Time);
/// <summary>送出的封包。Device 為裝置名稱，預設裝置為 null（D-049）。</summary>
public sealed record FrameSent(DateTimeOffset Time, SourceSpan Span, byte[] Bytes, string? Device = null) : ExecEvent(Time);
/// <summary>收到的封包。Device 為裝置名稱，預設裝置為 null（D-049）。</summary>
public sealed record FrameReceived(DateTimeOffset Time, SourceSpan Span, byte[] Bytes, TimeSpan Elapsed, string? Device = null) : ExecEvent(Time);
public sealed record LogEmitted(DateTimeOffset Time, SourceSpan Span, string Message) : ExecEvent(Time);
/// <summary>停在陳述句之前。CallStack 為呼叫路徑，由外到內，主程式為 null 或空（D-051）。</summary>
public sealed record Paused(DateTimeOffset Time, SourceSpan Span, PauseReason Reason,
    IReadOnlyList<CallFrame>? CallStack = null) : ExecEvent(Time);
/// <summary>try 攔截到錯誤（D-044）。CatchSpan 為處理它的 catch 子句；Kind 為錯誤本身的類別。</summary>
public sealed record ErrorCaught(DateTimeOffset Time, SourceSpan CatchSpan, ErrorKind Kind, Diagnostic Error) : ExecEvent(Time);
/// <summary>catch 執行 retry，回到 try 開頭（Attempt 從 1 起算）。</summary>
public sealed record TryRetried(DateTimeOffset Time, SourceSpan TrySpan, int Attempt) : ExecEvent(Time);
public sealed record ScriptFinished(DateTimeOffset Time, FinishStatus Status, Diagnostic? Error, FinallyResult? Finally) : ExecEvent(Time);

/// <summary>
/// 有界事件佇列（SPEC 8.3）。滿了時丟棄最舊的 FrameSent / FrameReceived / LineWaiting；
/// 其他事件不可丟（必要時暫時超過容量）。寫入端永遠不會被讀取端拖慢。
/// </summary>
public sealed class ExecEventQueue
{
    private readonly object _gate = new();
    private readonly LinkedList<ExecEvent> _items = new();
    private readonly Queue<LinkedListNode<ExecEvent>> _droppable = new();
    private TaskCompletionSource _signal = NewSignal();
    private bool _completed;

    public ExecEventQueue(int capacity = 10_000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
    public long DroppedCount { get; private set; }
    public int Count { get { lock (_gate) return _items.Count; } }

    public static bool IsDroppable(ExecEvent e) => e is FrameSent or FrameReceived or LineWaiting;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Write(ExecEvent e)
    {
        TaskCompletionSource toSignal;
        lock (_gate)
        {
            if (_completed) return;
            if (_items.Count >= Capacity)
            {
                if (!DropOldestDroppable())
                {
                    if (IsDroppable(e)) { DroppedCount++; return; }   // 沒有舊的可丟，就丟新的這筆
                }
            }
            var node = _items.AddLast(e);
            if (IsDroppable(e)) _droppable.Enqueue(node);
            toSignal = _signal;
            _signal = NewSignal();
        }
        toSignal.TrySetResult();
    }

    private bool DropOldestDroppable()
    {
        while (_droppable.Count > 0)
        {
            var node = _droppable.Dequeue();
            if (node.List is null) continue;   // 已被讀走
            _items.Remove(node);
            DroppedCount++;
            return true;
        }
        return false;
    }

    public bool TryRead(out ExecEvent e)
    {
        lock (_gate)
        {
            if (_items.First is { } first)
            {
                _items.RemoveFirst();
                e = first.Value;
                return true;
            }
        }
        e = null!;
        return false;
    }

    public void Complete()
    {
        TaskCompletionSource s;
        lock (_gate)
        {
            _completed = true;
            s = _signal;
        }
        s.TrySetResult();
    }

    public async IAsyncEnumerable<ExecEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        while (true)
        {
            ExecEvent? item = null;
            Task? wait = null;
            bool done = false;
            lock (_gate)
            {
                if (_items.First is { } first)
                {
                    _items.RemoveFirst();
                    item = first.Value;
                }
                else if (_completed) done = true;
                else wait = _signal.Task;
            }
            if (done) yield break;
            if (item is not null)
            {
                yield return item;
                continue;
            }
            await wait!.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>取出目前所有事件（測試用）。</summary>
    public List<ExecEvent> Drain()
    {
        var list = new List<ExecEvent>();
        while (TryRead(out var e)) list.Add(e);
        return list;
    }
}
