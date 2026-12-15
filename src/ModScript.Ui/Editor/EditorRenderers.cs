using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using ModScript.Language;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Editor;

/// <summary>
/// 編輯器配色（行狀態、徽章、margin、語法高亮）。淺色 / 深色各一組，
/// 與 Themes/Colors.*.axaml 的色調一致。
/// </summary>
internal sealed class EditorPalette
{
    private static IBrush B(uint rgb, byte alpha = 0xFF) =>
        new ImmutableSolidColorBrush(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    public required bool IsDark { get; init; }

    // 編輯器本體
    public required IBrush Background { get; init; }
    public required IBrush Foreground { get; init; }
    public required IBrush LineNumbers { get; init; }
    public required IBrush CurrentLine { get; init; }
    public required IBrush Selection { get; init; }
    public required IBrush Caret { get; init; }
    public required IBrush MarginBack { get; init; }

    // 行狀態
    public required IBrush Running { get; init; }
    public required IBrush Waiting { get; init; }
    public required IBrush Done { get; init; }
    public required IBrush Failed { get; init; }
    public required IBrush Stopped { get; init; }
    public required IBrush PausedFill { get; init; }
    public required IBrush PausedBar { get; init; }

    // margin 與徽章
    public required IBrush Breakpoint { get; init; }
    public required IBrush BreakpointRing { get; init; }
    public required IBrush CurrentArrow { get; init; }
    public required IBrush ArrowOutline { get; init; }
    public required IBrush BadgeFill { get; init; }
    public required IBrush BadgeText { get; init; }
    public required IBrush WaitBadgeFill { get; init; }
    public required IBrush WaitBadgeText { get; init; }
    public required IBrush ErrorSquiggle { get; init; }
    public required IBrush WarningSquiggle { get; init; }

    // #region 摺疊（D-057）
    public required IBrush FoldMarker { get; init; }
    public required IBrush FoldText { get; init; }

    /// <summary>xshd 的顏色（名稱 → #RRGGBB），載入語法定義時代入 $Name$。</summary>
    public required IReadOnlyDictionary<string, string> Syntax { get; init; }

    public static readonly Typeface BadgeFace = new(new FontFamily("Segoe UI, Noto Sans CJK TC, PingFang TC, sans-serif"), FontStyle.Normal, FontWeight.SemiBold);

    public IBrush? ForStatus(LineStatus s) => s switch
    {
        LineStatus.Running => Running,
        LineStatus.Waiting => Waiting,
        LineStatus.Done => Done,
        LineStatus.Failed => Failed,
        LineStatus.Stopped => Stopped,
        _ => null,
    };

    public static readonly EditorPalette Light = new()
    {
        IsDark = false,
        Background = B(0xFFFFFF),
        Foreground = B(0x1F2937),
        LineNumbers = B(0x9CA3AF),
        CurrentLine = B(0x000000, 0x10),
        Selection = B(0x3B82F6, 0x40),
        Caret = B(0x111827),
        MarginBack = B(0xF6F7F9),
        Running = B(0xFFF1B8),
        Waiting = B(0xFFD8A8),
        Done = B(0xE3F4E8),
        Failed = B(0xFAD4D4),
        Stopped = B(0xE7EAEE),
        PausedFill = B(0xDCE9FF),
        PausedBar = B(0x2563EB),
        Breakpoint = B(0xDC2626),
        BreakpointRing = B(0x991B1B),
        CurrentArrow = B(0x16A34A),
        ArrowOutline = B(0xFFFFFF),
        BadgeFill = B(0xEEF2FF),
        BadgeText = B(0x4338CA),
        WaitBadgeFill = B(0xFFEDD5),
        WaitBadgeText = B(0x9A3412),
        ErrorSquiggle = B(0xDC2626),
        WarningSquiggle = B(0xD97706),
        FoldMarker = B(0x9CA3AF),
        FoldText = B(0x6B7280),
        Syntax = new Dictionary<string, string>
        {
            ["Comment"] = "#6A8759", ["String"] = "#A3501A", ["Interpolation"] = "#7A3E9D",
            ["Keyword"] = "#1D4ED8", ["Space"] = "#7C3AED", ["Type"] = "#0E7490",
            ["Constant"] = "#B45309", ["Number"] = "#047857",
        },
    };

    public static readonly EditorPalette Dark = new()
    {
        IsDark = true,
        Background = B(0x1E2125),
        Foreground = B(0xD8DEE4),
        LineNumbers = B(0x5C6370),
        CurrentLine = B(0xFFFFFF, 0x0C),
        Selection = B(0x3B82F6, 0x55),
        Caret = B(0xE6E8EB),
        MarginBack = B(0x1A1D21),
        Running = B(0x4A3F12),
        Waiting = B(0x4D3014),
        Done = B(0x1D3527),
        Failed = B(0x4D2226),
        Stopped = B(0x2C3138),
        PausedFill = B(0x1F3A5F),
        PausedBar = B(0x6AA8FF),
        Breakpoint = B(0xEF4444),
        BreakpointRing = B(0xFCA5A5),
        CurrentArrow = B(0x4ADE80),
        ArrowOutline = B(0x1E2125),
        BadgeFill = B(0x312E81),
        BadgeText = B(0xC7D2FE),
        WaitBadgeFill = B(0x5A2A0C),
        WaitBadgeText = B(0xFDBA74),
        ErrorSquiggle = B(0xF87171),
        WarningSquiggle = B(0xFBBF24),
        FoldMarker = B(0x6B7280),
        FoldText = B(0x9CA3AF),
        Syntax = new Dictionary<string, string>
        {
            ["Comment"] = "#6A9955", ["String"] = "#E0A47A", ["Interpolation"] = "#D197D9",
            ["Keyword"] = "#6CB6FF", ["Space"] = "#C792EA", ["Type"] = "#4EC9B0",
            ["Constant"] = "#F0A35E", ["Number"] = "#B5CEA8",
        },
    };
}

/// <summary>
/// 行背景：執行中 / 等待 / 完成 / 失敗 / 停止；暫停行加藍色底與左側色條；
/// 迴圈行在行尾顯示「第 N 圈」，重試過的 try 行顯示「重試 N 次」，wait 行顯示輪詢次數與最後值。
/// 執行中的行在摺起來的區段裡時，改畫在摺起來的那一行（D-057）。
/// </summary>
internal sealed class LineStateRenderer(EditorViewModel vm, Func<EditorPalette> palette) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid) return;
        var t = vm.Tracker;
        var width = textView.Bounds.Width;

        foreach (var visual in textView.VisualLines)
        {
            var line = VisibleLine(visual, t);
            var top = visual.VisualTop - textView.VerticalOffset;
            var rect = new Rect(0, top, width, visual.Height);

            if (t.PausedLine == line)
            {
                dc.DrawRectangle(palette().PausedFill, null, rect);
                dc.DrawRectangle(palette().PausedBar, null, new Rect(0, top, 3, visual.Height));
            }
            else if (t.StatusOf(line) is var status && (status != LineStatus.Done || vm.ShowDoneLines)
                     && palette().ForStatus(status) is { } brush)
            {
                dc.DrawRectangle(brush, null, rect);
            }

            string? badge = null;
            IBrush fill = palette().BadgeFill, fg = palette().BadgeText;
            if (t.LoopCountOf(line) is { } n) badge = $"第 {n} 圈";
            if (t.RetryCountOf(line) is { } r) badge = $"重試 {r} 次";
            if (t.StatusOf(line) == LineStatus.Waiting && t.WaitOf(line) is { } w)
            {
                badge = $"等待中 #{w.PollCount}，最後值 {w.LastValue}" + (w.Held is { } held ? $"，{held}" : "");
                fill = palette().WaitBadgeFill;
                fg = palette().WaitBadgeText;
            }
            if (badge is null) continue;

            var text = new FormattedText(badge, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                EditorPalette.BadgeFace, Math.Max(10, textView.DefaultLineHeight * 0.62), fg);
            var endX = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.LineMiddle).X - textView.HorizontalOffset;
            var x = endX + 18;
            var h = text.Height + 2;
            var y = top + (visual.Height - h) / 2;
            dc.DrawRectangle(fill, null, new Rect(x - 6, y, text.Width + 12, h), h / 2, h / 2);
            dc.DrawText(text, new Point(x, y + 1));
        }
    }

    /// <summary>
    /// 這一個畫面行代表的程式行：一般是第一行；摺起來的區段裡有暫停或執行中的行時是那一行（D-057）。
    /// </summary>
    internal static int VisibleLine(VisualLine visual, LineStateTracker t)
    {
        int first = visual.FirstDocumentLine.LineNumber, last = visual.LastDocumentLine.LineNumber;
        if (last > first)
        {
            if (t.PausedLine is { } p && p > first && p <= last) return p;
            if (t.CurrentLine is { } c && c > first && c <= last) return c;
        }
        return first;
    }
}

/// <summary>靜態檢查結果的波浪底線。問題在摺起來的區段裡時，畫在區段名稱底下（D-057）。</summary>
internal sealed class DiagnosticRenderer(EditorViewModel vm, Func<EditorPalette> palette,
    Func<int, AvaloniaEdit.Folding.FoldingSection?> hiddenBy) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext dc)
    {
        FoldSquiggles = 0;
        if (!textView.VisualLinesValid || vm.Diagnostics.Count == 0) return;
        var doc = textView.Document;
        var folds = new Dictionary<AvaloniaEdit.Folding.FoldingSection, bool>();   // 摺起來的區段 → 裡面有沒有錯誤
        foreach (var d in vm.Diagnostics)
        {
            if (d.Span.StartLine < 1 || d.Span.StartLine > doc.LineCount) continue;
            if (hiddenBy(d.Span.StartLine) is { } fold)
            {
                folds[fold] = (folds.TryGetValue(fold, out var e) && e) || d.IsError;
                continue;
            }
            var line = doc.GetLineByNumber(d.Span.StartLine);
            var start = line.Offset + Math.Clamp(d.Span.StartCol - 1, 0, line.Length);
            var endLine = doc.GetLineByNumber(Math.Clamp(d.Span.EndLine, d.Span.StartLine, doc.LineCount));
            var end = d.Span.EndLine == d.Span.StartLine
                ? line.Offset + Math.Clamp(d.Span.EndCol - 1, 0, line.Length)
                : endLine.EndOffset;
            if (end <= start) end = Math.Min(start + 1, line.EndOffset);
            if (end <= start) { start = Math.Max(line.Offset, start - 1); end = start + 1; }

            var segment = new AvaloniaEdit.Document.TextSegment { StartOffset = start, EndOffset = Math.Min(end, doc.TextLength) };
            Squiggle(textView, dc, segment, d.IsError);
        }
        foreach (var (fold, isError) in folds) Squiggle(textView, dc, fold, isError);
        FoldSquiggles = folds.Count;
    }

    private void Squiggle(TextView textView, DrawingContext dc, AvaloniaEdit.Document.ISegment segment, bool isError)
    {
        var pen = new Pen(isError ? palette().ErrorSquiggle : palette().WarningSquiggle, 1.2);
        foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                double y = r.Bottom - 1.5;
                ctx.BeginFigure(new Point(r.Left, y), false);
                bool up = true;
                for (double x = r.Left + 2; x <= r.Right + 0.1; x += 2)
                {
                    ctx.LineTo(new Point(x, up ? y - 2 : y));
                    up = !up;
                }
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, pen, geo);
        }
    }

    /// <summary>上一次畫出的摺疊區段底線數（測試用）。</summary>
    internal int FoldSquiggles { get; private set; }
}

/// <summary>
/// 斷點與目前位置的 margin：點擊切換斷點；紅點為斷點，箭頭為目前 / 暫停的行。
/// 摺起來的區段裡有斷點時畫空心圓，執行中的行在裡面時箭頭畫在摺起來的那一行（D-057）。
/// </summary>
internal sealed class BreakpointMargin : AbstractMargin
{
    private readonly EditorViewModel _vm;
    private readonly Func<EditorPalette> palette;
    private const double MarginWidth = 20;

    public BreakpointMargin(EditorViewModel vm, Func<EditorPalette> palette)
    {
        _vm = vm;
        this.palette = palette;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "點擊設定 / 取消斷點（F9）");
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= Redraw;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += Redraw;
        InvalidateVisual();
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext dc)
    {
        dc.DrawRectangle(palette().MarginBack, null, new Rect(Bounds.Size));
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid) return;
        var t = _vm.Tracker;
        var bps = _vm.BreakpointLines.ToHashSet();
        var ring = new Pen(palette().BreakpointRing, 1);

        foreach (var visual in tv.VisualLines)
        {
            var first = visual.FirstDocumentLine.LineNumber;
            var line = LineStateRenderer.VisibleLine(visual, t);
            var top = visual.VisualTop - tv.VerticalOffset;
            var cy = top + visual.Height / 2;
            var r = Math.Min(6, visual.Height / 2 - 2);

            if (bps.Contains(first))
                dc.DrawEllipse(palette().Breakpoint, ring, new Point(MarginWidth / 2, cy), r, r);
            else if (bps.Any(b => b > first && b <= visual.LastDocumentLine.LineNumber))
                dc.DrawEllipse(null, new Pen(palette().Breakpoint, 1.5), new Point(MarginWidth / 2, cy), r - 1, r - 1);

            IBrush? arrow = t.PausedLine == line ? palette().PausedBar
                : t.CurrentLine == line ? palette().CurrentArrow : null;
            if (arrow is null) continue;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(4, cy - 5), true);
                ctx.LineTo(new Point(MarginWidth - 4, cy));
                ctx.LineTo(new Point(4, cy + 5));
                ctx.EndFigure(true);
            }
            dc.DrawGeometry(arrow, new Pen(palette().ArrowOutline, 1), geo);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var tv = TextView;
        if (tv is null) return;
        var y = e.GetPosition(tv).Y + tv.VerticalOffset;
        var visual = tv.GetVisualLineFromVisualTop(y);
        if (visual is null) return;
        _vm.ToggleBreakpoint(visual.FirstDocumentLine.LineNumber);
        e.Handled = true;
    }
}
