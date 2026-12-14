using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Logging;

namespace ModScript.Ui.Core.Services;

public sealed record ScriptRunOptions
{
    /// <summary>事件批次的間隔（SPEC M6：高亮更新節流至約 30 Hz）。</summary>
    public TimeSpan BatchInterval { get; init; } = TimeSpan.FromMilliseconds(33);

    /// <summary>批次計時用的 scheduler（測試可替換）。</summary>
    public IScheduler BatchScheduler { get; init; } = TaskPoolScheduler.Default;

    public InterpreterOptions Interpreter { get; init; } = new();
}

/// <inheritdoc cref="IScriptRunService"/>
public sealed class ScriptRunService : IScriptRunService
{
    private readonly ITransportProvider _transports;
    private readonly ScriptRunOptions _options;
    private readonly object _gate = new();
    private readonly BehaviorSubject<RunState> _state = new(RunState.Idle);
    private readonly Subject<IList<ExecEvent>> _batches = new();
    private readonly HashSet<int> _breakpoints = new();
    private ExecutionControl? _control;

    public ScriptRunService(ITransportProvider transports, ScriptRunOptions? options = null)
    {
        _transports = transports;
        _options = options ?? new ScriptRunOptions();
    }

    public RunState State => _state.Value;
    public IObservable<RunState> StateChanges => _state.DistinctUntilChanged();
    public IObservable<IList<ExecEvent>> EventBatches => _batches;
    public Task<ScriptResult>? Completion { get; private set; }

    public IReadOnlyCollection<int> Breakpoints { get { lock (_gate) return _breakpoints.ToArray(); } }

    public RunStartResult Start(RunRequest request)
    {
        lock (_gate)
        {
            if (State != RunState.Idle) throw new InvalidOperationException("已經在執行中");

            var compiled = ScriptCompiler.Compile(request.Source);
            if (compiled.HasErrors) return new RunStartResult(false, compiled);

            if (request.Breakpoints is not null)
            {
                _breakpoints.Clear();
                _breakpoints.UnionWith(request.Breakpoints);
            }
            var control = new ExecutionControl(request.StartPaused);
            foreach (var line in _breakpoints) control.SetBreakpoint(line);

            // log 檔：寫不進去時照常執行，原因放在結果裡給 UI 提醒（D-046）
            RunLogWriter? log = null;
            string? logError = null;
            if (request.Log is { } lr)
            {
                try { log = RunLogWriter.Create(lr.Settings, lr.ScriptName, request.Transport == TransportMode.Simulated); }
                catch (IOException ex) { logError = ex.Message; }
            }

            var interp = new Interpreter(compiled.Script!, _transports.Get(request.Transport), control, _options.Interpreter);
            _control = control;
            _state.OnNext(RunState.Running);

            // 原始事件 → 每 33ms 一批；raw 完成時 Buffer 會先送出剩下的事件再完成
            var raw = new Subject<ExecEvent>();
            var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            raw.Buffer(_options.BatchInterval, _options.BatchScheduler)
               .Where(b => b.Count > 0)
               .Subscribe(b => _batches.OnNext(b), () => delivered.TrySetResult());

            // log 檔在這個背景迴圈寫（原始事件、不經 30 Hz 批次），不佔 UI 執行緒，也不會被 GUI 的筆數上限截斷
            var pump = Task.Run(async () =>
            {
                try
                {
                    await foreach (var e in interp.Events.ReadAllAsync().ConfigureAwait(false))
                    {
                        if (e is Paused) SetStateIf(RunState.Paused, RunState.Running);
                        log?.Write(e);
                        raw.OnNext(e);
                    }
                }
                finally { log?.Dispose(); }
                raw.OnCompleted();
            });

            Completion = RunCore(interp, pump, delivered.Task, control);
            return new RunStartResult(true, compiled, log?.FilePath, logError);
        }
    }

    private async Task<ScriptResult> RunCore(Interpreter interp, Task pump, Task delivered, ExecutionControl control)
    {
        try
        {
            var result = await Task.Run(interp.RunAsync).ConfigureAwait(false);
            await pump.ConfigureAwait(false);
            await delivered.ConfigureAwait(false);   // 最後一批（含 ScriptFinished）送出後才回到 Idle
            return result;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_control, control)) _control = null;
                control.Dispose();
                _state.OnNext(RunState.Idle);
            }
        }
    }

    private void SetStateIf(RunState next, RunState expected)
    {
        lock (_gate)
        {
            if (State == expected) _state.OnNext(next);
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_control is null) return;
            _control.Run();
            if (State == RunState.Paused) _state.OnNext(RunState.Running);
        }
    }

    public void Step(StepKind kind = StepKind.Into)
    {
        lock (_gate)
        {
            if (_control is null) return;
            switch (kind)
            {
                case StepKind.Over: _control.StepOver(); break;
                case StepKind.Out: _control.StepOut(); break;
                default: _control.Step(); break;
            }
            if (State == RunState.Paused) _state.OnNext(RunState.Running);
        }
    }

    public void Pause()
    {
        lock (_gate) _control?.Pause();
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_control is null) return;
            _control.Stop();
            if (State is RunState.Running or RunState.Paused) _state.OnNext(RunState.Stopping);
        }
    }

    public async Task StopAndWaitAsync()
    {
        var completion = Completion;
        Stop();
        if (completion is not null)
        {
            try { await completion.ConfigureAwait(false); } catch { /* 結果已透過事件回報 */ }
        }
    }

    public void SetBreakpoints(IEnumerable<int> lines)
    {
        lock (_gate)
        {
            _breakpoints.Clear();
            _breakpoints.UnionWith(lines);
            if (_control is null) return;
            _control.ClearBreakpoints();
            foreach (var l in _breakpoints) _control.SetBreakpoint(l);
        }
    }

    public void Dispose()
    {
        _control?.Stop();
        _batches.OnCompleted();
        _state.OnCompleted();
    }
}
