using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using System.Xml;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using ModScript.Language.Completion;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Editor;

/// <summary>
/// AvalonEdit 包裝：語法高亮、斷點 margin、行狀態與錯誤底線、自動完成。
/// 重繪由 <see cref="EditorViewModel.VisualsChanged"/> 驅動（每個事件批次一次，約 30 Hz）。
/// </summary>
public sealed class ScriptEditor : ContentControl
{
    private static readonly Lazy<IHighlightingDefinition> LightHighlighting = new(() => LoadHighlighting(EditorPalette.Light));
    private static readonly Lazy<IHighlightingDefinition> DarkHighlighting = new(() => LoadHighlighting(EditorPalette.Dark));

    public static readonly StyledProperty<EditorViewModel?> ViewModelProperty =
        AvaloniaProperty.Register<ScriptEditor, EditorViewModel?>(nameof(ViewModel));

    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<ScriptEditor, bool>(nameof(IsDark));

    static ScriptEditor()
    {
        ViewModelProperty.Changed.AddClassHandler<ScriptEditor>((editor, e) =>
            editor.Attach((EditorViewModel?)e.OldValue, (EditorViewModel?)e.NewValue));
        IsDarkProperty.Changed.AddClassHandler<ScriptEditor>((editor, e) =>
            editor.ApplyPalette(e.NewValue is true ? EditorPalette.Dark : EditorPalette.Light));
    }

    private BreakpointMargin? _margin;
    private LineStateRenderer? _lineRenderer;
    private DiagnosticRenderer? _diagRenderer;
    private RegionFolding? _folding;
    private bool _redrawQueued;
    private EditorPalette _palette = EditorPalette.Light;

    public ScriptEditor()
    {
        Editor = new TextEditor
        {
            FontFamily = new FontFamily("Cascadia Mono, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 14,
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 2, 0, 0),
        };
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = true;
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            CaretMoved?.Invoke(this, EventArgs.Empty);
            RefreshCompletion();
        };
        Editor.TextArea.TextEntering += OnTextEntering;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        InputMethod = InputMethodSupport.Attach(Editor.TextArea);   // 顯示注音等輸入法組字中的文字
        _ = new BraceCompletion(Editor.TextArea) { CompletionOpen = () => _completion is not null };   // 打 { 自動補上 }
        ApplyPalette(EditorPalette.Light);
        Editor.TextArea.ContextMenu = CreateContextMenu();
        Content = Editor;
    }

    // ───────────── 右鍵選單 ─────────────

    /// <summary>剪下 / 複製 / 貼上 / 全選與切換斷點。執行中（唯讀）只能複製與全選。</summary>
    private ContextMenu CreateContextMenu()
    {
        MenuItem Item(string header, string? gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            return item;
        }

        var cut = Item("剪下", "Ctrl+X", () => Editor.Cut());
        var copy = Item("複製", "Ctrl+C", () => Editor.Copy());
        var paste = Item("貼上", "Ctrl+V", () => Editor.Paste());
        var selectAll = Item("全選", "Ctrl+A", () => Editor.SelectAll());
        var breakpoint = Item("切換斷點", "F9", ToggleBreakpointAtCaret);
        var menu = new ContextMenu { ItemsSource = new object[] { cut, copy, paste, new Separator(), selectAll, new Separator(), breakpoint } };
        void Refresh()
        {
            _completion?.Hide();
            cut.IsEnabled = paste.IsEnabled = !Editor.IsReadOnly;
            breakpoint.IsEnabled = ViewModel is not null;
        }
        menu.Opening += (_, _) => Refresh();   // 右鍵開啟
        menu.Opened += (_, _) => Refresh();    // 程式呼叫 Open() 時沒有 Opening
        return menu;
    }

    // ───────────── 自動完成（D-045） ─────────────

    private ScriptCompletionWindow? _completion;
    private bool _completionExplicit;

    /// <summary>目前開著的補全清單（測試用）。</summary>
    internal ScriptCompletionWindow? CompletionPopup => _completion;

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // 清單開著時打了非名稱字元（空白、運算子…）：關掉清單，不插入候選
        if (_completion is not null && e.Text is { Length: > 0 } && !ScriptCompletion.IsIdentChar(e.Text[0]))
            _completion.Hide();
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (_completion is not null || e.Text is not { Length: 1 }) return;   // 開著時由 caret 移動更新
        // 名稱字元只在單字開頭跳出（打到一半按過 Esc 就不再打擾）；其他字元（空白、:、,、=）交給情境決定
        ShowCompletion(explicitRequest: false, wordStartOnly: ScriptCompletion.IsIdentChar(e.Text[0]));
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            ShowCompletion(explicitRequest: true, wordStartOnly: false);
            e.Handled = true;
        }
    }

    /// <summary>依游標位置開出補全清單；沒有該開的情境時什麼都不做。</summary>
    internal void ShowCompletion(bool explicitRequest, bool wordStartOnly = false)
    {
        if (Editor.IsReadOnly || TopLevel.GetTopLevel(this) is null) return;
        var r = ScriptCompletion.Complete(Editor.Document.Text, Editor.CaretOffset);
        if (r is null || !r.ShouldOpen(explicitRequest)) return;
        if (wordStartOnly && r.Prefix.Length != 1) return;

        _completion?.Hide();
        var window = new ScriptCompletionWindow(Editor.TextArea) { StartOffset = r.StartOffset };
        window.Closed += (_, _) => { if (_completion == window) _completion = null; };
        _completion = window;
        _completionExplicit = explicitRequest;
        window.Show();
        window.SetItems(r.Matching);
    }

    /// <summary>清單開著時，依目前輸入重新篩選；沒有相符或已經完全打完時關閉。</summary>
    private void RefreshCompletion()
    {
        if (_completion is not { } window) return;
        var r = ScriptCompletion.Complete(Editor.Document.Text, Editor.CaretOffset);
        if (r is null || r.StartOffset != window.StartOffset || !r.ShouldOpen(_completionExplicit))
        {
            window.Hide();
            return;
        }
        window.SetItems(r.Matching);
    }

    public TextEditor Editor { get; }

    /// <summary>深色主題（由 MainViewModel.IsDarkTheme 繫結）。</summary>
    public bool IsDark
    {
        get => GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    internal EditorPalette Palette => _palette;

    /// <summary>輸入法 client（組字顯示）。</summary>
    internal EditorInputMethodClient InputMethod { get; }

    private void ApplyPalette(EditorPalette p)
    {
        _palette = p;
        InputMethod.Layer.BackgroundBrush = p.Background;
        Editor.Background = p.Background;
        Editor.Foreground = p.Foreground;
        Editor.LineNumbersForeground = p.LineNumbers;
        Editor.SyntaxHighlighting = p.IsDark ? DarkHighlighting.Value : LightHighlighting.Value;
        var area = Editor.TextArea;
        area.TextView.CurrentLineBackground = p.CurrentLine;
        area.SelectionBrush = p.Selection;
        area.SelectionForeground = null;
        area.Caret.CaretBrush = p.Caret;
        // 摺疊欄與摺起來的區段名稱（FoldingMargin 的顏色是可繼承的附加屬性；區段名稱的顏色是靜態的）
        area.SetValue(FoldingMargin.FoldingMarkerBrushProperty, p.FoldMarker);
        area.SetValue(FoldingMargin.FoldingMarkerBackgroundBrushProperty, p.Background);
        area.SetValue(FoldingMargin.SelectedFoldingMarkerBrushProperty, p.Foreground);
        area.SetValue(FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty, p.Background);
        FoldingElementGenerator.TextBrush = p.FoldText;
        OnVisualsChanged(this, EventArgs.Empty);
    }

    public EditorViewModel? ViewModel
    {
        get => GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public event EventHandler? CaretMoved;

    public int CaretLine => Editor.TextArea.Caret.Line;
    public int CaretColumn => Editor.TextArea.Caret.Column;

    /// <summary>#region 摺疊（測試用）。</summary>
    internal RegionFolding? Folding => _folding;

    /// <summary>錯誤底線（測試用）。</summary>
    internal DiagnosticRenderer? DiagnosticLayer => _diagRenderer;

    private void Attach(EditorViewModel? old, EditorViewModel? vm)
    {
        var area = Editor.TextArea;
        if (old is not null)
        {
            old.VisualsChanged -= OnVisualsChanged;
            old.RevealRequested -= OnRevealRequested;
            old.PropertyChanged -= OnVmPropertyChanged;
            if (_margin is not null) area.LeftMargins.Remove(_margin);
            if (_lineRenderer is not null) area.TextView.BackgroundRenderers.Remove(_lineRenderer);
            if (_diagRenderer is not null) area.TextView.BackgroundRenderers.Remove(_diagRenderer);
            _folding?.Dispose();   // FoldingManager 只對目前的文件有效，換文件前先拿掉
            _folding = null;
        }
        if (vm is null) return;

        Editor.Document = vm.Document;
        Editor.IsReadOnly = vm.IsReadOnly;
        _folding = new RegionFolding(area, vm);
        _margin = new BreakpointMargin(vm, () => _palette);
        area.LeftMargins.Insert(0, _margin);
        _lineRenderer = new LineStateRenderer(vm, () => _palette);
        _diagRenderer = new DiagnosticRenderer(vm, () => _palette, line => _folding?.HiddenBy(line));
        area.TextView.BackgroundRenderers.Add(_lineRenderer);
        area.TextView.BackgroundRenderers.Add(_diagRenderer);

        vm.VisualsChanged += OnVisualsChanged;
        vm.RevealRequested += OnRevealRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.PropertyName == nameof(EditorViewModel.IsReadOnly))
        {
            Editor.IsReadOnly = ViewModel.IsReadOnly;
            if (Editor.IsReadOnly) _completion?.Hide();   // 開始執行就收起清單
        }
        if (e.PropertyName == nameof(EditorViewModel.Diagnostics)) OnVisualsChanged(this, EventArgs.Empty);
    }

    private void OnVisualsChanged(object? sender, EventArgs e)
    {
        // 合併同一個 dispatcher 週期內的多次要求
        if (_redrawQueued) return;
        _redrawQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _redrawQueued = false;
            if (ViewModel?.Tracker.PausedLine is { } paused) _folding?.Reveal(paused);   // 停在摺起來的區段裡：展開
            var area = Editor.TextArea;
            area.TextView.InvalidateVisual();
            foreach (var layer in area.TextView.Layers) layer.InvalidateVisual();
            _margin?.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void OnRevealRequested(object? sender, int line)
    {
        if (line < 1 || line > Editor.Document.LineCount) return;
        _folding?.Reveal(line);
        Editor.ScrollTo(line, 1);
        if (Editor.IsReadOnly) return;   // 執行中只捲動，不移動游標（避免跟著跳）
        Editor.TextArea.Caret.Line = line;
        Editor.TextArea.Caret.Column = 1;
    }

    /// <summary>F9：切換游標所在行的斷點。</summary>
    public void ToggleBreakpointAtCaret() => ViewModel?.ToggleBreakpoint(CaretLine);

    /// <summary>載入 xshd，並把 $Name$ 換成該主題的顏色。</summary>
    internal static IHighlightingDefinition LoadHighlighting(EditorPalette palette)
    {
        using var stream = typeof(ScriptEditor).Assembly.GetManifestResourceStream("ModScript.Ui.Editor.ModScript.xshd")
            ?? throw new InvalidOperationException("找不到 ModScript.xshd");
        var xml = new StreamReader(stream).ReadToEnd();
        foreach (var (name, color) in palette.Syntax) xml = xml.Replace($"${name}$", color);
        if (xml.Contains("foreground=\"$")) throw new InvalidOperationException("xshd 有未定義的主題顏色");
        using var reader = XmlReader.Create(new StringReader(xml));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
