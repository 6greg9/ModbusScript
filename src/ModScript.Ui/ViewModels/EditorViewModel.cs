using System.Reactive.Disposables;
using System.Reactive.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ICSharpCode.AvalonEdit.Document;
using ModScript.Language;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Infrastructure;

namespace ModScript.Ui.ViewModels;

/// <summary>
/// 編輯器：文件、斷點（以 TextAnchor 跟著編輯移動）、行狀態、即時靜態檢查。
/// 直接持有 AvalonEdit 的 TextDocument（非視覺物件），讓斷點能跟著文字移動。
/// </summary>
public sealed partial class EditorViewModel : ObservableObject, IDisposable
{
    private readonly List<TextAnchor> _breakpoints = new();
    private readonly CompositeDisposable _subscriptions = new();
    private int[] _lastBreakpointLines = [];

    public EditorViewModel(IScriptCheckService check, AppSchedulers schedulers)
    {
        Document = new TextDocument();

        // 即時靜態檢查：文字變更 → 400ms 沒有再改 → 背景檢查 → 回 UI 更新
        var changes = Observable.FromEventPattern<EventHandler, EventArgs>(h => Document.TextChanged += h, h => Document.TextChanged -= h)
            .Select(_ => Document.CreateSnapshot());
        _subscriptions.Add(changes
            .Throttle(TimeSpan.FromMilliseconds(400), schedulers.Background)
            .Select(s => Observable.FromAsync(ct => check.CheckAsync(s.Text, ct)))
            .Switch()
            .ObserveOn(schedulers.Ui)
            .Subscribe(r => Diagnostics = r.Diagnostics));

        Document.Changed += (_, _) => RaiseBreakpointsChangedIfMoved();

        // 行狀態是以行號記錄的：執行結束後一改動文字，行號就可能對不上，所以清掉上次的執行結果。
        // 執行中編輯器是唯讀的，不會走到這裡。
        Document.TextChanged += (_, _) =>
        {
            if (IsReadOnly || Tracker.IsEmpty) return;
            Tracker.Reset(null);
            NotifyVisualsChanged();
        };
    }

    public TextDocument Document { get; }
    public LineStateTracker Tracker { get; } = new();

    [ObservableProperty]
    private bool _isReadOnly;

    /// <summary>執行時自動捲動到目前的行。</summary>
    [ObservableProperty]
    private bool _followExecution = true;

    [ObservableProperty]
    private IReadOnlyList<Diagnostic> _diagnostics = [];

    /// <summary>行狀態有變化，View 需要重繪（每個事件批次最多一次，約 30 Hz）。</summary>
    public event EventHandler? VisualsChanged;

    /// <summary>要求 View 捲動到某一行（並選取）。</summary>
    public event EventHandler<int>? RevealRequested;

    public event EventHandler? BreakpointsChanged;

    public IReadOnlyList<int> BreakpointLines =>
        _breakpoints.Where(a => !a.IsDeleted).Select(a => a.Line).Distinct().Order().ToArray();

    public bool HasBreakpoint(int line) => _breakpoints.Any(a => !a.IsDeleted && a.Line == line);

    [RelayCommand]
    public void ToggleBreakpoint(int line)
    {
        if (line < 1 || line > Document.LineCount) return;
        var existing = _breakpoints.Where(a => a.IsDeleted || a.Line == line).ToList();
        if (existing.Any(a => !a.IsDeleted))
        {
            foreach (var a in existing) _breakpoints.Remove(a);
        }
        else
        {
            var anchor = Document.CreateAnchor(Document.GetLineByNumber(line).Offset);
            anchor.SurviveDeletion = true;
            anchor.MovementType = AnchorMovementType.BeforeInsertion;
            _breakpoints.Add(anchor);
        }
        RaiseBreakpointsChanged();
    }

    [RelayCommand]
    public void ClearBreakpoints()
    {
        _breakpoints.Clear();
        RaiseBreakpointsChanged();
    }

    private void RaiseBreakpointsChangedIfMoved()
    {
        if (!BreakpointLines.SequenceEqual(_lastBreakpointLines)) RaiseBreakpointsChanged();
    }

    private void RaiseBreakpointsChanged()
    {
        _lastBreakpointLines = BreakpointLines.ToArray();
        BreakpointsChanged?.Invoke(this, EventArgs.Empty);
        VisualsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>換成新的文字（開檔、新檔）：清除斷點、行狀態與 undo。</summary>
    public void Load(string text)
    {
        _breakpoints.Clear();
        Document.Text = text;
        Document.UndoStack.ClearAll();
        Tracker.Reset(null);
        RaiseBreakpointsChanged();
    }

    /// <summary>目前文字的每一行（封包面板顯示行文字用，執行開始時擷取）。</summary>
    public string[] SnapshotLines() => Document.Text.Replace("\r\n", "\n").Split('\n');

    public void NotifyVisualsChanged() => VisualsChanged?.Invoke(this, EventArgs.Empty);

    public void Reveal(int line) => RevealRequested?.Invoke(this, line);

    public void Dispose() => _subscriptions.Dispose();
}
