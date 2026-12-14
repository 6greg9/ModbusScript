using ModScript.Language;

namespace ModScript.Runtime;

public enum ExecutionState { Running, Paused, Stopping }

/// <summary>
/// Run / Step / Pause / Stop / 斷點（SPEC 8.2）。執行緒安全，可由 UI 或 CLI 執行緒呼叫。
/// Interpreter 在每個陳述句執行前呼叫 <see cref="BeforeStatementAsync"/>。
/// </summary>
public sealed class ExecutionControl : IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<int> _breakpoints = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource? _resume;
    private bool _pauseRequested;
    private bool _stepRequested;
    private bool _suppressPausing;
    /// <summary>Step 停下的條件：下一個呼叫深度 ≤ 這個值的陳述句（D-051）。Step Into 為 int.MaxValue。</summary>
    private int _stepMaxDepth = int.MaxValue;
    /// <summary>最近一個陳述句的呼叫深度（主程式為 0）。</summary>
    private int _lastDepth;

    /// <param name="startPaused">true 時在第一個陳述句之前就停下（以 Step 開始）。</param>
    public ExecutionControl(bool startPaused = false) => _stepRequested = startPaused;

    /// <summary>Interpreter 設定，用來送出 <see cref="Paused"/> 事件。</summary>
    internal Action<ExecEvent>? Emit { get; set; }

    public CancellationToken StopToken => _stop.Token;
    public bool IsStopRequested => _stop.IsCancellationRequested;

    public ExecutionState State
    {
        get
        {
            lock (_gate)
            {
                if (_stop.IsCancellationRequested) return ExecutionState.Stopping;
                return _resume is not null ? ExecutionState.Paused : ExecutionState.Running;
            }
        }
    }

    /// <summary>目前停在的位置（未暫停時為 null）。</summary>
    public SourceSpan? PausedAt { get; private set; }

    // ───────────── 斷點 ─────────────

    public void SetBreakpoint(int line) { lock (_gate) _breakpoints.Add(line); }
    public void RemoveBreakpoint(int line) { lock (_gate) _breakpoints.Remove(line); }
    public bool ToggleBreakpoint(int line)
    {
        lock (_gate)
        {
            if (_breakpoints.Remove(line)) return false;
            _breakpoints.Add(line);
            return true;
        }
    }
    public void ClearBreakpoints() { lock (_gate) _breakpoints.Clear(); }
    public IReadOnlyCollection<int> Breakpoints { get { lock (_gate) return _breakpoints.ToArray(); } }

    // ───────────── 指令 ─────────────

    /// <summary>連續執行，遇到斷點停下。</summary>
    public void Run()
    {
        lock (_gate)
        {
            _pauseRequested = false;
            _stepRequested = false;
            _stepMaxDepth = int.MaxValue;
            ReleaseLocked();
        }
    }

    /// <summary>Step Into：執行一個陳述句後停下（進入區塊或副程式時停在第一行）。</summary>
    public void Step()
    {
        lock (_gate)
        {
            _stepRequested = true;
            _stepMaxDepth = int.MaxValue;
            ReleaseLocked();
        }
    }

    /// <summary>Step Over：和 Step 相同，但呼叫副程式的那一行整個執行完才停（D-051）。</summary>
    public void StepOver()
    {
        lock (_gate)
        {
            _stepRequested = true;
            _stepMaxDepth = _lastDepth;
            ReleaseLocked();
        }
    }

    /// <summary>Step Out：執行到目前的副程式結束，停在呼叫端的下一個陳述句；在主程式裡等同 Run（D-051）。</summary>
    public void StepOut()
    {
        lock (_gate)
        {
            _pauseRequested = false;
            _stepRequested = _lastDepth > 0;
            _stepMaxDepth = _lastDepth > 0 ? _lastDepth - 1 : int.MaxValue;
            ReleaseLocked();
        }
    }

    /// <summary>目前陳述句完成後停下（不中斷進行中的 Modbus 交易）。</summary>
    public void Pause()
    {
        lock (_gate)
        {
            if (_resume is null) _pauseRequested = true;
        }
    }

    /// <summary>取消執行並跳到 finally。</summary>
    public void Stop()
    {
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ReleaseLocked()
    {
        var r = _resume;
        _resume = null;
        PausedAt = null;
        r?.TrySetResult();
    }

    /// <summary>finally 執行期間不因斷點 / Step / Pause 停下（見 docs/decisions.md）。</summary>
    internal void EnterFinally()
    {
        lock (_gate)
        {
            _suppressPausing = true;
            ReleaseLocked();
        }
    }

    public ValueTask BeforeStatementAsync(SourceSpan span, CancellationToken ct) => BeforeStatementAsync(span, null, ct);

    /// <param name="callStack">呼叫路徑（由外到內）；主程式為 null 或空。長度就是呼叫深度（D-051）。</param>
    public async ValueTask BeforeStatementAsync(SourceSpan span, IReadOnlyList<CallFrame>? callStack, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task wait;
        PauseReason reason;
        var depth = callStack?.Count ?? 0;
        lock (_gate)
        {
            if (_suppressPausing) return;
            _lastDepth = depth;
            if (_breakpoints.Contains(span.StartLine)) reason = PauseReason.Breakpoint;
            else if (_stepRequested && depth <= _stepMaxDepth) reason = PauseReason.Step;
            else if (_pauseRequested) reason = PauseReason.Pause;
            else return;

            _stepRequested = false;
            _pauseRequested = false;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PausedAt = span;
            wait = _resume.Task;
        }
        Emit?.Invoke(new Paused(DateTimeOffset.Now, span, reason, callStack));
        try
        {
            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ct.IsCancellationRequested) { _resume = null; PausedAt = null; }
            }
        }
    }

    public void Dispose() => _stop.Dispose();
}
