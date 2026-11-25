using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using ModScript.Language;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Editor;

/// <summary>編輯器的配色（與 Themes/Theme.xaml 一致）。</summary>
internal static class EditorPalette
{
    private static SolidColorBrush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static readonly Brush Running = B(0xFFFFF1B8);
    public static readonly Brush Waiting = B(0xFFFFD8A8);
    public static readonly Brush Done = B(0xFFE3F4E8);
    public static readonly Brush Failed = B(0xFFFAD4D4);
    public static readonly Brush Stopped = B(0xFFE7EAEE);
    public static readonly Brush PausedFill = B(0xFFDCE9FF);
    public static readonly Brush PausedBar = B(0xFF2563EB);
    public static readonly Brush Breakpoint = B(0xFFDC2626);
    public static readonly Brush BreakpointRing = B(0xFF991B1B);
    public static readonly Brush CurrentArrow = B(0xFF16A34A);
    public static readonly Brush BadgeFill = B(0xFFEEF2FF);
    public static readonly Brush BadgeText = B(0xFF4338CA);
    public static readonly Brush WaitBadgeFill = B(0xFFFFEDD5);
    public static readonly Brush WaitBadgeText = B(0xFF9A3412);
    public static readonly Brush ErrorSquiggle = B(0xFFDC2626);
    public static readonly Brush WarningSquiggle = B(0xFFD97706);
    public static readonly Brush MarginBack = B(0xFFF6F7F9);

    public static readonly Typeface BadgeFace = new(new FontFamily("Segoe UI, Microsoft JhengHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static Brush? ForStatus(LineStatus s) => s switch
    {
        LineStatus.Running => Running,
        LineStatus.Waiting => Waiting,
        LineStatus.Done => Done,
        LineStatus.Failed => Failed,
        LineStatus.Stopped => Stopped,
        _ => null,
    };
}

/// <summary>
/// 行背景：執行中 / 等待 / 完成 / 失敗 / 停止；暫停行加藍色底與左側色條；
/// 迴圈行在行尾顯示「第 N 圈」，wait 行顯示輪詢次數與最後值。
/// </summary>
internal sealed class LineStateRenderer(EditorViewModel vm) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid) return;
        var t = vm.Tracker;
        double width = Math.Max(textView.ActualWidth, ((System.Windows.Controls.Primitives.IScrollInfo)textView).ExtentWidth) + textView.HorizontalOffset;
        double pixels = VisualTreeHelper.GetDpi(textView).PixelsPerDip;

        foreach (var visual in textView.VisualLines)
        {
            var line = visual.FirstDocumentLine.LineNumber;
            var top = visual.VisualTop - textView.VerticalOffset;
            var rect = new Rect(0, top, width, visual.Height);

            if (t.PausedLine == line)
            {
                dc.DrawRectangle(EditorPalette.PausedFill, null, rect);
                dc.DrawRectangle(EditorPalette.PausedBar, null, new Rect(0, top, 3, visual.Height));
            }
            else if (EditorPalette.ForStatus(t.StatusOf(line)) is { } brush)
            {
                dc.DrawRectangle(brush, null, rect);
            }

            string? badge = null;
            Brush fill = EditorPalette.BadgeFill, fg = EditorPalette.BadgeText;
            if (t.LoopCountOf(line) is { } n) badge = $"第 {n} 圈";
            if (t.StatusOf(line) == LineStatus.Waiting && t.WaitOf(line) is { } w)
            {
                badge = $"等待中 #{w.PollCount}，最後值 {w.LastValue}";
                fill = EditorPalette.WaitBadgeFill;
                fg = EditorPalette.WaitBadgeText;
            }
            if (badge is null) continue;

            var text = new FormattedText(badge, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                EditorPalette.BadgeFace, Math.Max(10, textView.DefaultLineHeight * 0.62), fg, pixels);
            var endX = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.LineMiddle).X - textView.HorizontalOffset;
            var x = endX + 18;
            var h = text.Height + 2;
            var y = top + (visual.Height - h) / 2;
            dc.DrawRoundedRectangle(fill, null, new Rect(x - 6, y, text.Width + 12, h), h / 2, h / 2);
            dc.DrawText(text, new Point(x, y + 1));
        }
    }
}

/// <summary>靜態檢查結果的波浪底線。</summary>
internal sealed class DiagnosticRenderer(EditorViewModel vm) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid || vm.Diagnostics.Count == 0) return;
        var doc = textView.Document;
        foreach (var d in vm.Diagnostics)
        {
            if (d.Span.StartLine < 1 || d.Span.StartLine > doc.LineCount) continue;
            var line = doc.GetLineByNumber(d.Span.StartLine);
            var start = line.Offset + Math.Clamp(d.Span.StartCol - 1, 0, line.Length);
            var endLine = doc.GetLineByNumber(Math.Clamp(d.Span.EndLine, d.Span.StartLine, doc.LineCount));
            var end = d.Span.EndLine == d.Span.StartLine
                ? line.Offset + Math.Clamp(d.Span.EndCol - 1, 0, line.Length)
                : endLine.EndOffset;
            if (end <= start) end = Math.Min(start + 1, line.EndOffset);
            if (end <= start) { start = Math.Max(line.Offset, start - 1); end = start + 1; }

            var pen = new Pen(d.IsError ? EditorPalette.ErrorSquiggle : EditorPalette.WarningSquiggle, 1.2);
            pen.Freeze();
            var segment = new ICSharpCode.AvalonEdit.Document.TextSegment { StartOffset = start, EndOffset = Math.Min(end, doc.TextLength) };
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    double y = r.Bottom - 1.5;
                    ctx.BeginFigure(new Point(r.Left, y), false, false);
                    bool up = true;
                    for (double x = r.Left + 2; x <= r.Right + 0.1; x += 2)
                    {
                        ctx.LineTo(new Point(x, up ? y - 2 : y), true, false);
                        up = !up;
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
        }
    }
}

/// <summary>斷點與目前位置的 margin：點擊切換斷點；紅點為斷點，箭頭為目前 / 暫停的行。</summary>
internal sealed class BreakpointMargin : AbstractMargin
{
    private readonly EditorViewModel _vm;
    private const double MarginWidth = 20;

    public BreakpointMargin(EditorViewModel vm)
    {
        _vm = vm;
        Cursor = Cursors.Hand;
        ToolTip = "點擊設定 / 取消斷點（F9）";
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

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(EditorPalette.MarginBack, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid) return;
        var t = _vm.Tracker;
        var bps = _vm.BreakpointLines.ToHashSet();
        var ring = new Pen(EditorPalette.BreakpointRing, 1);
        ring.Freeze();

        foreach (var visual in tv.VisualLines)
        {
            var line = visual.FirstDocumentLine.LineNumber;
            var top = visual.VisualTop - tv.VerticalOffset;
            var cy = top + visual.Height / 2;
            var r = Math.Min(6, visual.Height / 2 - 2);

            if (bps.Contains(line))
                dc.DrawEllipse(EditorPalette.Breakpoint, ring, new Point(MarginWidth / 2, cy), r, r);

            Brush? arrow = t.PausedLine == line ? EditorPalette.PausedBar
                : t.CurrentLine == line ? EditorPalette.CurrentArrow : null;
            if (arrow is null) continue;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(4, cy - 5), true, true);
                ctx.LineTo(new Point(MarginWidth - 4, cy), true, false);
                ctx.LineTo(new Point(4, cy + 5), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(arrow, new Pen(Brushes.White, 1), geo);
        }
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var tv = TextView;
        if (tv is null) return;
        var y = e.GetPosition(tv).Y + tv.VerticalOffset;
        var visual = tv.GetVisualLineFromVisualTop(y);
        if (visual is null) return;
        _vm.ToggleBreakpoint(visual.FirstDocumentLine.LineNumber);
        e.Handled = true;
    }
}
