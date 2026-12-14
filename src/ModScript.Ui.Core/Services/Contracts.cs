using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Logging;
using ModScript.Runtime.Transport;

namespace ModScript.Ui.Core.Services;

/// <summary>執行器的整體狀態（給 UI 決定哪些命令可用）。</summary>
public enum RunState { Idle, Running, Paused, Stopping }

/// <summary>單步的方式（D-051）。沒有副程式時三者中的 Into 與 Over 相同。</summary>
public enum StepKind { Into, Over, Out }

/// <summary>連到真實裝置，或使用記憶體內的模擬裝置（FakeTransport）。</summary>
public enum TransportMode { Device, Simulated }

public sealed record RunRequest(
    string Source,
    bool StartPaused = false,
    IReadOnlyCollection<int>? Breakpoints = null,
    TransportMode Transport = TransportMode.Device,
    RunLogRequest? Log = null);

/// <summary>這次執行要寫 log 檔（D-046）。ScriptName 用在檔名與第一行。</summary>
public sealed record RunLogRequest(RunLogSettings Settings, string ScriptName);

/// <summary>
/// Start 的結果：靜態檢查有錯時 Started = false，診斷在 Compilation 內。
/// 有要求寫 log 時，LogFile 為這次的檔案；寫不進去時 LogError 為原因（script 照常執行）。
/// </summary>
public sealed record RunStartResult(bool Started, ParseResult Compilation, string? LogFile = null, string? LogError = null);

/// <summary>
/// 執行 script 的業務邏輯：編譯、建立 Interpreter / ExecutionControl、把事件節流成批次、維護 RunState。
/// 所有成員都可以從 UI 執行緒呼叫；觀察者會在背景執行緒收到通知，需自行 ObserveOn。
/// </summary>
public interface IScriptRunService : IDisposable
{
    RunState State { get; }

    /// <summary>狀態變化（BehaviorSubject 語意：訂閱時立即收到目前狀態）。</summary>
    IObservable<RunState> StateChanges { get; }

    /// <summary>約 30 Hz 的事件批次。每次執行的最後一批一定包含 ScriptFinished。</summary>
    IObservable<IList<ExecEvent>> EventBatches { get; }

    /// <summary>目前這次執行的完成工作（沒有執行中時為 null）。</summary>
    Task<ScriptResult>? Completion { get; }

    RunStartResult Start(RunRequest request);
    void Resume();
    /// <summary>暫停中單步；預設 Step Into（D-051 的 Over / Out 見 <see cref="StepKind"/>）。</summary>
    void Step(StepKind kind = StepKind.Into);
    void Pause();
    void Stop();

    /// <summary>停止並等待 finally 結束（關閉視窗時使用）。</summary>
    Task StopAndWaitAsync();

    IReadOnlyCollection<int> Breakpoints { get; }
    void SetBreakpoints(IEnumerable<int> lines);
}

/// <summary>靜態檢查（parse + analyze），在背景執行緒進行。</summary>
public interface IScriptCheckService
{
    Task<ParseResult> CheckAsync(string source, CancellationToken ct = default);
}

/// <summary>.mbs 檔案讀寫（UTF-8）。</summary>
public interface IScriptFileService
{
    Task<string> LoadAsync(string path, CancellationToken ct = default);
    Task SaveAsync(string path, string text, CancellationToken ct = default);
}

/// <summary>依模式提供 transport factory。</summary>
public interface ITransportProvider
{
    ITransportFactory Get(TransportMode mode);

    /// <summary>最近一次模擬執行所用的模擬裝置（檢視或測試用）。</summary>
    SimulatedNetwork? Simulation { get; }
}
