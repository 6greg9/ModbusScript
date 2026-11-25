using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Editor;

/// <summary>
/// AvalonEdit 包裝：語法高亮、斷點 margin、行狀態與錯誤底線。
/// 重繪由 <see cref="EditorViewModel.VisualsChanged"/> 驅動（每個事件批次一次，約 30 Hz）。
/// </summary>
public sealed class ScriptEditor : ContentControl
{
    private static readonly Lazy<IHighlightingDefinition> Highlighting = new(LoadHighlighting);

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(EditorViewModel), typeof(ScriptEditor),
        new PropertyMetadata(null, (d, e) => ((ScriptEditor)d).Attach((EditorViewModel?)e.OldValue, (EditorViewModel?)e.NewValue)));

    private BreakpointMargin? _margin;
    private LineStateRenderer? _lineRenderer;
    private DiagnosticRenderer? _diagRenderer;
    private bool _redrawQueued;

    public ScriptEditor()
    {
        Editor = new TextEditor
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft JhengHei UI"),
            FontSize = 14,
            ShowLineNumbers = true,
            SyntaxHighlighting = Highlighting.Value,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 2, 0, 0),
            LineNumbersForeground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
        };
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = true;
        Editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromArgb(0x10, 0, 0, 0));
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        Editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved?.Invoke(this, EventArgs.Empty);
        Content = Editor;
    }

    public TextEditor Editor { get; }

    public EditorViewModel? ViewModel
    {
        get => (EditorViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public event EventHandler? CaretMoved;

    public int CaretLine => Editor.TextArea.Caret.Line;
    public int CaretColumn => Editor.TextArea.Caret.Column;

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
        }
        if (vm is null) return;

        Editor.Document = vm.Document;
        Editor.IsReadOnly = vm.IsReadOnly;
        _margin = new BreakpointMargin(vm);
        area.LeftMargins.Insert(0, _margin);
        _lineRenderer = new LineStateRenderer(vm);
        _diagRenderer = new DiagnosticRenderer(vm);
        area.TextView.BackgroundRenderers.Add(_lineRenderer);
        area.TextView.BackgroundRenderers.Add(_diagRenderer);

        vm.VisualsChanged += OnVisualsChanged;
        vm.RevealRequested += OnRevealRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.PropertyName == nameof(EditorViewModel.IsReadOnly)) Editor.IsReadOnly = ViewModel.IsReadOnly;
        if (e.PropertyName == nameof(EditorViewModel.Diagnostics)) OnVisualsChanged(this, EventArgs.Empty);
    }

    private void OnVisualsChanged(object? sender, EventArgs e)
    {
        // 合併同一個 dispatcher 週期內的多次要求
        if (_redrawQueued) return;
        _redrawQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _redrawQueued = false;
            Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Background);
            Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);
            _margin?.InvalidateVisual();
        });
    }

    private void OnRevealRequested(object? sender, int line)
    {
        if (line < 1 || line > Editor.Document.LineCount) return;
        Editor.ScrollTo(line, 1);
        if (Editor.IsReadOnly) return;   // 執行中只捲動，不移動游標（避免跟著跳）
        Editor.TextArea.Caret.Line = line;
        Editor.TextArea.Caret.Column = 1;
    }

    /// <summary>F9：切換游標所在行的斷點。</summary>
    public void ToggleBreakpointAtCaret() => ViewModel?.ToggleBreakpoint(CaretLine);

    private static IHighlightingDefinition LoadHighlighting()
    {
        using var stream = typeof(ScriptEditor).Assembly.GetManifestResourceStream("ModScript.Ui.Editor.ModScript.xshd")
            ?? throw new InvalidOperationException("找不到 ModScript.xshd");
        using var reader = XmlReader.Create(stream);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
