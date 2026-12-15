using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace ModScript.Ui.Editor;

/// <summary>
/// 編輯器的輸入法（注音、倉頡、日文…）支援。
/// AvaloniaEdit 12.0.0 內建的 client 宣告不支援組字（SupportsPreedit = false），SetPreeditText 也是空的：
/// Windows 的輸入法照樣在組字，但組字中的文字沒有任何地方顯示，看起來像「打了沒反應」，選字確定後字才出現。
/// 這裡換成自己的 client：支援組字，組字中的文字由 <see cref="PreeditLayer"/> 畫在游標位置。
/// 選字確定的文字仍走一般的 TextInput，和 AvaloniaEdit 原本相同。
/// </summary>
internal sealed class EditorInputMethodClient : TextInputMethodClient
{
    private readonly TextArea _textArea;

    public EditorInputMethodClient(TextArea textArea, PreeditLayer layer)
    {
        _textArea = textArea;
        Layer = layer;
        textArea.Caret.PositionChanged += (_, _) => RaiseCursorRectangleChanged();
        textArea.TextView.ScrollOffsetChanged += (_, _) => RaiseCursorRectangleChanged();
        textArea.LostFocus += (_, _) => Layer.SetText(null, null);   // 失去焦點時不留下組字中的文字
    }

    public PreeditLayer Layer { get; }

    public override Visual TextViewVisual => _textArea;

    public override bool SupportsPreedit => true;

    /// <summary>不提供前後文：Windows 的輸入法用不到，AvaloniaEdit 原本的實作也有欄位換算的問題。</summary>
    public override bool SupportsSurroundingText => false;

    public override string SurroundingText => "";

    public override TextSelection Selection
    {
        get => new(0, 0);
        set { }
    }

    /// <summary>游標在 TextArea 座標中的位置；輸入法用來擺選字視窗。</summary>
    public override Rect CursorRectangle
    {
        get
        {
            var view = _textArea.TextView;
            if (view.TransformToVisual(_textArea) is not { } transform) return default;
            return PreeditLayer.CaretRect(_textArea).TransformToAABB(transform);
        }
    }

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorPos) => Layer.SetText(preeditText, cursorPos);
}

/// <summary>
/// 畫組字中的文字：在游標位置、用編輯器的字型，填滿背景蓋住後面的字並加底線（和一般編輯器的行內組字相同）。
/// 放在 TextView 的游標圖層之上，座標就是 TextView 的座標。
/// </summary>
internal sealed class PreeditLayer : Control
{
    private readonly TextArea _textArea;

    public PreeditLayer(TextArea textArea)
    {
        _textArea = textArea;
        IsHitTestVisible = false;
        textArea.TextView.ScrollOffsetChanged += (_, _) => { if (Text is not null) InvalidateVisual(); };
    }

    /// <summary>組字中的文字；沒有在組字時為 null。</summary>
    public string? Text { get; private set; }

    /// <summary>組字中的游標位置（字元索引）；輸入法沒有提供時為 null。</summary>
    public int? CursorPos { get; private set; }

    /// <summary>背景色（蓋住後面的字），跟著編輯器的深淺色。</summary>
    public IBrush? BackgroundBrush { get; set; }

    /// <summary>上一次畫出的文字範圍（TextView 座標，測試用）。</summary>
    internal Rect? TextBounds { get; private set; }

    public void SetText(string? text, int? cursorPos)
    {
        text = string.IsNullOrEmpty(text) ? null : text;
        if (text == Text && cursorPos == CursorPos) return;
        (Text, CursorPos) = (text, cursorPos);
        InvalidateVisual();
    }

    /// <summary>游標在 TextView 座標中的範圍（已扣掉捲動）。</summary>
    internal static Rect CaretRect(TextArea textArea) =>
        textArea.Caret.CalculateCaretRectangle().Translate(-(Vector)textArea.TextView.ScrollOffset);

    private FormattedText Format(string text, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(_textArea.FontFamily), _textArea.FontSize, brush);

    public override void Render(DrawingContext context)
    {
        TextBounds = null;
        if (Text is null) return;
        var caret = CaretRect(_textArea);
        var foreground = _textArea.Foreground ?? Brushes.Black;
        var text = Format(Text, foreground);
        var bounds = new Rect(caret.X, caret.Y, text.WidthIncludingTrailingWhitespace, Math.Max(caret.Height, text.Height));
        TextBounds = bounds;

        if (BackgroundBrush is not null) context.FillRectangle(BackgroundBrush, bounds.Inflate(new Thickness(0, 0, 2, 0)));
        context.DrawText(text, bounds.TopLeft);
        context.DrawLine(new Pen(foreground, 1), new Point(bounds.Left, bounds.Bottom - 1), new Point(bounds.Right, bounds.Bottom - 1));

        // 組字中的游標（例如在注音組字中用方向鍵移動）
        if (CursorPos is { } pos && pos >= 0 && pos < Text.Length)
        {
            var x = bounds.Left + Format(Text[..pos], foreground).WidthIncludingTrailingWhitespace;
            context.DrawLine(new Pen(foreground, 1.5), new Point(x, bounds.Top + 1), new Point(x, bounds.Bottom - 2));
        }
    }
}

internal static class InputMethodSupport
{
    /// <summary>
    /// 接上輸入法：TextArea 取得焦點要 client 時，在 AvaloniaEdit 的 class handler 之後換成我們的 client。
    /// 唯讀（執行中）時和 AvaloniaEdit 一樣不提供 client。
    /// </summary>
    public static EditorInputMethodClient Attach(TextArea textArea)
    {
        var layer = new PreeditLayer(textArea);
        textArea.TextView.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
        var client = new EditorInputMethodClient(textArea, layer);
        textArea.AddHandler(InputElement.TextInputMethodClientRequestedEvent, (_, e) =>
        {
            e.Client = textArea.IsReadOnly ? null : client;
        });
        return client;
    }
}
