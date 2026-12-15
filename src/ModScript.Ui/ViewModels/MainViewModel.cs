using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Logging;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;
using ReactiveUI;

namespace ModScript.Ui.ViewModels;

/// <summary>
/// 主畫面。業務邏輯在 Core 的 service；這裡只負責協調：
/// - CommunityToolkit：可繫結屬性（[ObservableProperty]）與檔案命令（[RelayCommand]）。
/// - ReactiveUI / Rx：Run / Step / Pause / Stop（ReactiveCommand，可否執行由 RunState 推導）、
///   事件批次、經過時間計時。
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public const string DefaultScript = """
        // ModScript — F5 執行、F10 單步、F9 斷點；勾選「模擬裝置」可在沒有 PLC 時試跑
        connect tcp "127.0.0.1:502" unit 1 timeout 1s

        hr[0] = 0
        repeat 5 as i {
            hr[10 + i] = i * 100
            log "寫入 hr[{10 + i}] = {i * 100}"
            delay 200ms
        }

        loop {
            hr[0] = hr[0] + 1
            if hr[0] >= 3 {
                break
            }
            delay 300ms
        }
        log "完成，hr[0] = {hr[0]}"

        finally {
            coil[0] = OFF
        }
        """;

    private readonly IScriptRunService _run;
    private readonly IScriptFileService _files;
    private readonly IDialogService _dialogs;
    private readonly IThemeService _theme;
    private readonly IAppSettingsService _settings;
    private readonly bool _settingsLoaded;
    private readonly AppSchedulers _schedulers;
    private readonly CompositeDisposable _subscriptions = new();
    private readonly Stopwatch _clock = new();
    private string? _lastResult;
    private string? _finishMessage;
    private Func<int, string> _lineText = _ => "";

    public MainViewModel(
        IScriptRunService run,
        IScriptFileService files,
        IDialogService dialogs,
        AppSchedulers schedulers,
        EditorViewModel editor,
        PacketsViewModel packets,
        OutputViewModel output,
        ProblemsViewModel problems,
        IThemeService theme,
        IAppSettingsService settings)
    {
        _settings = settings;
        WriteLogFile = settings.Current.WriteLogFile;
        LogIncludesPackets = settings.Current.LogIncludesPackets;
        _settingsLoaded = true;
        _theme = theme;
        _theme.Changed += (_, _) => OnPropertyChanged(string.Empty);   // IsDarkTheme / ThemeLabel
        _run = run;
        _files = files;
        _dialogs = dialogs;
        _schedulers = schedulers;
        Editor = editor;
        Editor.FollowExecution = settings.Current.FollowExecution;
        Editor.ShowDoneLines = settings.Current.ShowDoneLines;
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.FollowExecution))
                _settings.Update(s => s with { FollowExecution = Editor.FollowExecution });
            else if (e.PropertyName == nameof(EditorViewModel.ShowDoneLines))
                _settings.Update(s => s with { ShowDoneLines = Editor.ShowDoneLines });
        };
        Packets = packets;
        Output = output;
        Problems = problems;

        var state = this.WhenAnyValue(x => x.RunState);
        RunCommand = Reactive(ExecuteRun, state.Select(s => s is RunState.Idle or RunState.Paused));
        StepCommand = Reactive(() => ExecuteStep(StepKind.Over), state.Select(s => s is RunState.Idle or RunState.Paused));
        StepIntoCommand = Reactive(() => ExecuteStep(StepKind.Into), state.Select(s => s is RunState.Idle or RunState.Paused));
        StepOutCommand = Reactive(() => ExecuteStep(StepKind.Out), state.Select(s => s == RunState.Paused));
        PauseCommand = Reactive(_run.Pause, state.Select(s => s == RunState.Running));
        StopCommand = Reactive(_run.Stop, state.Select(s => s is RunState.Running or RunState.Paused));

        _subscriptions.Add(_run.StateChanges.ObserveOn(schedulers.Ui).Subscribe(OnStateChanged));
        _subscriptions.Add(_run.EventBatches.ObserveOn(schedulers.Ui).Subscribe(ApplyBatch));

        // 執行中每 100ms 更新經過時間
        _subscriptions.Add(state
            .Select(s => s == RunState.Idle
                ? Observable.Empty<long>()
                : Observable.Interval(TimeSpan.FromMilliseconds(100), schedulers.Ui))
            .Switch()
            .Subscribe(_ => ElapsedText = FormatElapsed(_clock.Elapsed)));

        _subscriptions.Add(Editor.WhenAnyValue(x => x.Diagnostics).Subscribe(Problems.Update));
        Editor.BreakpointsChanged += (_, _) => _run.SetBreakpoints(Editor.BreakpointLines);
        Editor.Document.TextChanged += (_, _) => IsDirty = true;

        Editor.Load(DefaultScript);
        IsDirty = false;
    }

    private ReactiveCommand<Unit, Unit> Reactive(Action action, IObservable<bool> canExecute)
    {
        var cmd = ReactiveCommand.Create(action, canExecute, _schedulers.Ui);
        _subscriptions.Add(cmd.ThrownExceptions.Subscribe(ex => Output.Log.Add(OutputKind.Error, ex.Message)));
        return cmd;
    }

    // ───────────── 主題 ─────────────

    public AppThemeMode ThemeMode => _theme.Mode;
    public bool IsDarkTheme => _theme.IsDark;

    public string ThemeLabel => _theme.Mode switch
    {
        AppThemeMode.Light => "淺色",
        AppThemeMode.Dark => "深色",
        _ => "跟隨系統",
    };

    [RelayCommand]
    private void CycleTheme() => _theme.SetMode(_theme.Mode switch
    {
        AppThemeMode.System => AppThemeMode.Light,
        AppThemeMode.Light => AppThemeMode.Dark,
        _ => AppThemeMode.System,
    });

    public EditorViewModel Editor { get; }
    public PacketsViewModel Packets { get; }
    public OutputViewModel Output { get; }
    public ProblemsViewModel Problems { get; }

    public ReactiveCommand<Unit, Unit> RunCommand { get; }
    /// <summary>單步（F10）：Step Over，呼叫副程式的那一行整個執行完才停；沒有副程式時就是逐行（D-051）。</summary>
    public ReactiveCommand<Unit, Unit> StepCommand { get; }
    /// <summary>進入（F11）：Step Into，會進入副程式。</summary>
    public ReactiveCommand<Unit, Unit> StepIntoCommand { get; }
    /// <summary>跳出（Shift+F11）：執行到目前的副程式結束。</summary>
    public ReactiveCommand<Unit, Unit> StepOutCommand { get; }
    public ReactiveCommand<Unit, Unit> PauseCommand { get; }
    public ReactiveCommand<Unit, Unit> StopCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(StateText), nameof(CanChangeLogPackets))]
    [NotifyCanExecuteChangedFor(nameof(NewCommand), nameof(OpenCommand), nameof(FormatCommand))]
    private RunState _runState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(DocumentName))]
    private string? _filePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private bool _isDirty;

    /// <summary>使用記憶體內的模擬裝置（FakeTransport）取代真實連線。</summary>
    [ObservableProperty]
    private bool _useSimulator;

    /// <summary>執行時寫入 log 檔（D-046），選擇記在 settings.json。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeLogPackets))]
    private bool _writeLogFile;

    /// <summary>「含封包」只在閒置且有寫 log 時可以改。</summary>
    public bool CanChangeLogPackets => IsIdle && WriteLogFile;

    /// <summary>log 檔包含封包與 wait 輪詢。</summary>
    [ObservableProperty]
    private bool _logIncludesPackets;

    partial void OnWriteLogFileChanged(bool value)
    {
        if (_settingsLoaded) _settings.Update(s => s with { WriteLogFile = value });
    }

    partial void OnLogIncludesPacketsChanged(bool value)
    {
        if (_settingsLoaded) _settings.Update(s => s with { LogIncludesPackets = value });
    }

    /// <summary>log 檔的資料夾（執行檔目錄下的 logs\；測試可替換）。</summary>
    internal string LogDirectory { get; set; } = RunLogSettings.DefaultDirectory;

    [ObservableProperty]
    private string _statusText = "就緒";

    [ObservableProperty]
    private string _elapsedText = "";

    /// <summary>下方分頁的索引（D-053）。</summary>
    public const int OutputTab = 0, PacketsTab = 1, ProblemsTab = 2;

    /// <summary>下方分頁：<see cref="OutputTab"/>、<see cref="PacketsTab"/>、<see cref="ProblemsTab"/>。</summary>
    [ObservableProperty]
    private int _selectedBottomTab;

    public bool IsIdle => RunState == RunState.Idle;
    public string DocumentName => FilePath is null ? "未命名.mbs" : Path.GetFileName(FilePath);
    public string Title => $"{DocumentName}{(IsDirty ? " *" : "")} — ModScript";

    public string StateText => RunState switch
    {
        RunState.Running => "執行中",
        RunState.Paused => "已暫停",
        RunState.Stopping => "停止中…",
        _ => _lastResult ?? "閒置",
    };

    // ───────────── 執行控制 ─────────────

    private void ExecuteRun()
    {
        if (RunState == RunState.Paused) _run.Resume();
        else StartRun(startPaused: false);
    }

    private void ExecuteStep(StepKind kind)
    {
        if (RunState == RunState.Paused) _run.Step(kind);
        else StartRun(startPaused: true);
    }

    private void StartRun(bool startPaused)
    {
        var lines = Editor.SnapshotLines();
        _lineText = l => l >= 1 && l <= lines.Length ? StripComment(lines[l - 1]).Trim() : "";
        Packets.Log.LineText = _lineText;
        var log = WriteLogFile
            ? new RunLogRequest(new RunLogSettings { Path = LogDirectory, Trace = LogIncludesPackets },
                FilePath is null ? "untitled" : Path.GetFileNameWithoutExtension(FilePath))
            : null;
        var result = _run.Start(new RunRequest(
            Editor.Document.Text,
            startPaused,
            Editor.BreakpointLines,
            UseSimulator ? TransportMode.Simulated : TransportMode.Device,
            log));

        if (!result.Started)
        {
            var diags = result.Compilation.Diagnostics;
            Editor.Diagnostics = diags;
            var n = diags.Count(d => d.IsError);
            Output.Log.Add(OutputKind.Error, $"靜態檢查失敗：{n} 個錯誤，未執行");
            StatusText = "靜態檢查失敗";
            SelectedBottomTab = ProblemsTab;
            if (diags.FirstOrDefault(d => d.IsError) is { } first) Editor.Reveal(first.Span.StartLine);
            return;
        }

        Editor.Diagnostics = result.Compilation.Diagnostics;
        Editor.Tracker.Reset(result.Compilation.Script);
        Packets.Clear();
        SelectedBottomTab = OutputTab;
        if (result.LogFile is { } logFile)
            Output.Log.Add(OutputKind.Info, $"log 檔：{logFile}");
        else if (result.LogError is { } logError)
            Output.Log.Add(OutputKind.Warning, $"{logError}。這次執行不寫 log 檔（script 照常執行）；請把程式放到可以寫入的資料夾，或取消勾選「寫入 log」");
        _lastResult = null;
        _finishMessage = null;
        _clock.Restart();
        ElapsedText = FormatElapsed(TimeSpan.Zero);
        Editor.NotifyVisualsChanged();
    }

    private void OnStateChanged(RunState state)
    {
        RunState = state;
        Editor.IsReadOnly = state != RunState.Idle;
        if (state == RunState.Idle) _clock.Stop();
        UpdateStatus();
    }

    /// <summary>套用一個事件批次（UI 執行緒，約 30 Hz）。</summary>
    internal void ApplyBatch(IList<ExecEvent> batch)
    {
        var before = Editor.Tracker.CurrentLine;
        foreach (var e in batch)
        {
            Editor.Tracker.Apply(e);
            Packets.Log.Apply(e);
            Output.Log.Apply(e);
            if (e is ScriptFinished f) OnFinished(f);
        }
        Packets.Refresh();
        Editor.NotifyVisualsChanged();
        if (Editor.FollowExecution && Editor.Tracker.CurrentLine is { } cur && cur != before) Editor.Reveal(cur);
        UpdateStatus();
    }

    private void OnFinished(ScriptFinished f)
    {
        _clock.Stop();
        ElapsedText = FormatElapsed(_clock.Elapsed);
        _lastResult = f.Status switch
        {
            FinishStatus.Completed => "完成",
            FinishStatus.Stopped => "已停止",
            _ => "失敗",
        };
        if (f.Finally is { Status: not FinallyStatus.Completed }) _lastResult += "（finally 未完成）";
        _finishMessage = _lastResult;
        if (f.Error is { } err)
        {
            Editor.Reveal(err.Span.StartLine);
            _finishMessage = $"失敗：L{err.Span.StartLine} {err.Code} {err.Message}";
        }
        else if (f.Finally is { Error: { } fe })
        {
            _finishMessage = $"{_lastResult}：L{fe.Span.StartLine} {fe.Code} {fe.Message}";
        }
        OnPropertyChanged(nameof(StateText));
    }

    private void UpdateStatus()
    {
        var t = Editor.Tracker;
        if (_finishMessage is not null)
        {
            // 已收到 ScriptFinished（RunState 可能稍後才回到 Idle）
            StatusText = _finishMessage;
            OnPropertyChanged(nameof(StateText));
            return;
        }
        switch (RunState)
        {
            case RunState.Running:
                StatusText = t.CurrentLine is { } l ? $"L{l}  {_lineText(l)}" : "";
                break;
            case RunState.Paused:
                var reason = t.PauseReason switch
                {
                    PauseReason.Breakpoint => "斷點",
                    PauseReason.Step => "單步",
                    _ => "暫停",
                };
                // 停在副程式內：附上呼叫路徑（D-051）
                var where = t.PausedCallStack.Count == 0 ? "" : $"，在 {t.PausedCallStack[^1].Name} 內，呼叫路徑：{CallFrame.Describe(t.PausedCallStack)}";
                var keys = t.PausedCallStack.Count == 0 ? "F5 繼續、F10 單步、F11 進入" : "F5 繼續、F10 單步、F11 進入、Shift+F11 跳出";
                StatusText = t.PausedLine is { } p ? $"停在 L{p}（{reason}{where}）— {keys}" : "已暫停";
                break;
            case RunState.Stopping:
                StatusText = "停止中，執行 finally…";
                break;
        }
        OnPropertyChanged(nameof(StateText));
    }

    private static string FormatElapsed(TimeSpan t) =>
        t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

    private static string StripComment(string line)
    {
        bool inString = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c == '#' || (c == '/' && i + 1 < line.Length && line[i + 1] == '/')) return line[..i];
        }
        return line;
    }

    // ───────────── log 檔與匯出（D-046） ─────────────

    [RelayCommand]
    private async Task OpenLogFolderAsync()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            await _dialogs.OpenFolderAsync(LogDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync($"無法開啟 log 資料夾 {LogDirectory}：{ex.Message}");
        }
    }

    /// <summary>把輸出面板目前的內容存成檔案。</summary>
    [RelayCommand]
    private async Task ExportOutputAsync()
    {
        var name = $"{Path.GetFileNameWithoutExtension(DocumentName)}_輸出_{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.log";
        try
        {
            var path = await _dialogs.PickExportFileAsync(name);
            if (path is null) return;
            await File.WriteAllTextAsync(path, Output.Log.ToText(), new System.Text.UTF8Encoding(false));
            StatusText = $"已匯出 {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync($"無法匯出輸出：{ex.Message}");
        }
    }

    // ───────────── 格式化 ─────────────

    /// <summary>格式化（Ctrl+Shift+F）。caretLine 由 View 傳入，格式化後游標停在對應的行。</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Format(int? caretLine)
    {
        var before = Editor.Document.Text;
        var result = Editor.Format(caretLine);
        if (!result.Succeeded)
        {
            Editor.Diagnostics = result.Diagnostics;
            SelectedBottomTab = ProblemsTab;
            StatusText = "有語法錯誤，無法格式化";
            if (result.Diagnostics.FirstOrDefault(d => d.IsError) is { } first) Editor.Reveal(first.Span.StartLine);
            return;
        }
        StatusText = Editor.Document.Text == before ? "格式已正確" : "已格式化（Ctrl+Z 復原）";
    }

    // ───────────── 檔案 ─────────────

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task NewAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        Editor.Load("connect tcp \"127.0.0.1:502\"\n\n");
        FilePath = null;
        IsDirty = false;
        ResetRunViews();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task OpenAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        try
        {
            var path = await _dialogs.PickOpenFileAsync();
            if (path is not null) await OpenFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync($"無法選擇檔案：{ex.Message}");
        }
    }

    public async Task OpenFileAsync(string path, bool showError = true)
    {
        try
        {
            var text = await _files.LoadAsync(path);
            Editor.Load(text);
            FilePath = Path.GetFullPath(path);
            IsDirty = false;
            ResetRunViews();
            Output.Log.Add(OutputKind.Info, $"開啟 {FilePath}");
        }
        catch (Exception ex) when (showError && (ex is IOException or UnauthorizedAccessException))
        {
            await _dialogs.ShowErrorAsync($"無法開啟 {path}：{ex.Message}");
        }
    }

    [RelayCommand]
    private Task<bool> SaveAsync() => FilePath is null ? SaveAsAsyncCore() : SaveToAsync(FilePath);

    [RelayCommand]
    private Task<bool> SaveAsAsync() => SaveAsAsyncCore();

    private async Task<bool> SaveAsAsyncCore()
    {
        try
        {
            var path = await _dialogs.PickSaveFileAsync(FilePath);
            return path is not null && await SaveToAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync($"無法選擇儲存位置：{ex.Message}");
            return false;
        }
    }

    private async Task<bool> SaveToAsync(string path)
    {
        try
        {
            await _files.SaveAsync(path, Editor.Document.Text);
            FilePath = Path.GetFullPath(path);
            IsDirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync($"無法儲存 {path}：{ex.Message}");
            return false;
        }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!IsDirty) return true;
        return await _dialogs.AskSaveChangesAsync(DocumentName) switch
        {
            SaveChoice.Save => await SaveAsync(),
            SaveChoice.Discard => true,
            _ => false,
        };
    }

    private void ResetRunViews()
    {
        Editor.Tracker.Reset(null);
        Packets.Clear();
        _lastResult = null;
        _finishMessage = null;
        StatusText = "就緒";
        ElapsedText = "";
        Editor.NotifyVisualsChanged();
    }

    /// <summary>關閉視窗前：執行中先停止並等 finally，再確認未儲存的變更。</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_run.State != RunState.Idle)   // 以 service 為準（VM 的 RunState 經過 dispatcher，可能慢一拍）
        {
            if (!await _dialogs.ConfirmAsync("script 執行中。要停止（會執行 finally）並關閉嗎？")) return false;
            await _run.StopAndWaitAsync();
        }
        return await ConfirmDiscardAsync();
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        Editor.Dispose();
    }
}
