using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Editor;

/// <summary>
/// #region 摺疊（D-057）：用 AvaloniaEdit 的 FoldingManager，區段由 <see cref="RegionScanner"/> 找出。
/// 文字改變後在下一個 dispatcher 週期重新掃描；整份文字被換掉（格式化、復原格式化）時依順序保留摺疊狀態；
/// 開新檔或開檔（<see cref="EditorViewModel.TextLoaded"/>）時全部展開。
/// </summary>
internal sealed class RegionFolding : IDisposable
{
    private readonly EditorViewModel _vm;
    private readonly TextDocument _document;
    private bool _updateQueued;
    private bool[]? _keepFolded;   // 整份換掉前的摺疊狀態（依區段順序）

    public RegionFolding(TextArea textArea, EditorViewModel vm)
    {
        _vm = vm;
        _document = textArea.Document;
        Manager = FoldingManager.Install(textArea);
        _document.Changing += OnChanging;
        _document.Changed += OnChanged;
        vm.TextLoaded += OnTextLoaded;
        Update();
    }

    public FoldingManager Manager { get; }

    public void Dispose()
    {
        _document.Changing -= OnChanging;
        _document.Changed -= OnChanged;
        _vm.TextLoaded -= OnTextLoaded;
        FoldingManager.Uninstall(Manager);
    }

    private void OnChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (e.Offset == 0 && e.RemovalLength == _document.TextLength && _document.TextLength > 0)
            _keepFolded = Manager.AllFoldings.Select(f => f.IsFolded).ToArray();
    }

    private void OnChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_updateQueued) return;
        _updateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _updateQueued = false;
            Update();
        }, DispatcherPriority.Normal);
    }

    private void OnTextLoaded(object? sender, EventArgs e)
    {
        _keepFolded = null;
        Manager.Clear();   // 新的檔案：不沿用上一個檔案的摺疊
        Update();
    }

    /// <summary>依目前文字重新產生區段。</summary>
    public void Update()
    {
        var regions = RegionScanner.Scan(_document.Text);
        var foldings = new List<NewFolding>(regions.Count);
        foreach (var r in regions)
        {
            var start = _document.GetLineByNumber(r.StartLine);
            var end = _document.GetLineByNumber(r.EndLine);
            foldings.Add(new NewFolding(start.Offset + r.StartColumn - 1, end.EndOffset) { Name = r.Title });
        }

        var keep = _keepFolded;
        _keepFolded = null;
        if (keep is not null) Manager.Clear();
        Manager.UpdateFoldings(foldings, -1);
        if (keep is not null && keep.Length == foldings.Count)
        {
            int i = 0;
            foreach (var f in Manager.AllFoldings) f.IsFolded = keep[i++];
        }
    }

    private int LineOf(int offset) => _document.GetLineByOffset(Math.Clamp(offset, 0, _document.TextLength)).LineNumber;

    /// <summary>把藏住某一行的摺疊全部展開（跳到該行、執行停在該行時）。</summary>
    public void Reveal(int line)
    {
        foreach (var f in Manager.AllFoldings.Where(f => f.IsFolded).ToList())
            if (LineOf(f.StartOffset) < line && line <= LineOf(f.EndOffset)) f.IsFolded = false;
    }

    /// <summary>藏住某一行的最外層摺疊；那一行看得到時為 null。</summary>
    public FoldingSection? HiddenBy(int line) =>
        Manager.AllFoldings.Where(f => f.IsFolded && LineOf(f.StartOffset) < line && line <= LineOf(f.EndOffset))
            .MinBy(f => f.StartOffset);
}
