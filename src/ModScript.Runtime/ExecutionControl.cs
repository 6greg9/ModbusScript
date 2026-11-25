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
            ReleaseLocked();
        }
    }

    /// <summary>執行一個陳述句後停下（進入區塊時停在區塊第一行）。</summary>
    public void Step()
    {
        lock (_gate)
        {
            _stepRequested = true;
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

    public async ValueTask BeforeStatementAsync(SourceSpan span, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task wait;
        PauseReason reason;
        lock (_gate)
        {
            if (_suppressPausing) return;
            if (_breakpoints.Contains(span.StartLine)) reason = PauseReason.Breakpoint;
            else if (_stepRequested) reason = PauseReason.Step;
            else if (_pauseRequested) reason = PauseReason.Pause;
            else return;

            _stepRequested = false;
            _pauseRequested = false;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PausedAt = span;
            wait = _resume.Task;
        }
        Emit?.Invoke(new Paused(DateTimeOffset.Now, span, reason));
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
