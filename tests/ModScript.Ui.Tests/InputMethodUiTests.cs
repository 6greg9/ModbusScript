using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media.Imaging;
using ModScript.Ui.Editor;
using ModScript.Ui.Views;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>輸入法（注音等）：組字中的文字要畫在游標位置，選字確定後才寫進文件。</summary>
public class InputMethodUiTests
{
    private static TextInputMethodClient? RequestClient(ScriptEditor editor)
    {
        var e = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        editor.Editor.TextArea.RaiseEvent(e);
        return e.Client;
    }

    /// <summary>視窗畫面中某個範圍的像素（BGRA）。</summary>
    private static byte[] Pixels(Avalonia.Controls.Window window, PixelRect r)
    {
        using var frame = window.CaptureRenderedFrame()!;
        using var fb = frame.Lock();
        var bytes = new byte[r.Width * r.Height * 4];
        for (int y = 0; y < r.Height; y++)
            Marshal.Copy(fb.Address + (r.Y + y) * fb.RowBytes + r.X * 4, bytes, y * r.Width * 4, r.Width * 4);
        return bytes;
    }

    [Fact]
    public Task Preedit_IsDrawnAtCaret_WithoutChangingDocument_CommitInserts() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        vm.Editor.Load("connect tcp \"127.0.0.1\"\nlog \"\"\n");
        var window = new MainWindow(vm) { ShowInTaskbar = false, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            var editor = await Find<ScriptEditor>(window, "ScriptEditor");
            var area = editor.Editor.TextArea;
            area.Focus();
            await WaitUntil(() => area.TextView.VisualLinesValid);
            area.Caret.Offset = vm.Editor.Document.GetLineByNumber(2).Offset + 5;   // log "▌"
            var original = vm.Editor.Document.Text;

            var client = Assert.IsType<EditorInputMethodClient>(RequestClient(editor));
            Assert.True(client.SupportsPreedit);

            // 選字視窗的位置：游標所在的那一行
            var caret = PreeditLayer.CaretRect(area);
            var cursor = client.CursorRectangle;
            Assert.True(cursor.Height > 0);
            Assert.Equal(area.TextView.TranslatePoint(caret.TopLeft, area)!.Value, cursor.TopLeft);

            var layer = client.Layer;
            var origin = layer.TranslatePoint(caret.TopLeft, window)!.Value;
            var region = new PixelRect((int)origin.X, (int)origin.Y, 40, (int)caret.Height);
            var before = Pixels(window, region);

            client.SetPreeditText("ㄨㄛˇ", 3);
            var during = Pixels(window, region);
            Assert.Equal("ㄨㄛˇ", layer.Text);
            var bounds = Assert.IsType<Rect>(layer.TextBounds);
            Assert.Equal(caret.X, bounds.X, 3);
            Assert.True(bounds.Width > 10);
            Assert.NotEqual(before, during);                          // 畫面上看得到組字
            Assert.Equal(original, vm.Editor.Document.Text);           // 組字不寫進文件

            // 選字確定：輸入法清掉組字，送出文字
            client.SetPreeditText(null);
            window.KeyTextInput("我");
            Pixels(window, region);
            Assert.Null(layer.Text);
            Assert.Null(layer.TextBounds);
            Assert.Equal("log \"我\"", vm.Editor.Document.GetText(vm.Editor.Document.GetLineByNumber(2)));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ReadOnly_NoClient_AndLosingFocusClearsPreedit() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        vm.Editor.Load("log \"a\"\n");
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            var editor = await Find<ScriptEditor>(window, "ScriptEditor");
            editor.Editor.TextArea.Focus();
            var client = Assert.IsType<EditorInputMethodClient>(RequestClient(editor));
            client.SetPreeditText("ㄅ");
            Assert.Equal("ㄅ", client.Layer.Text);

            (await Find<Avalonia.Controls.CheckBox>(window, "FollowExecutionCheck")).Focus();   // 焦點離開編輯器
            await WaitUntil(() => !editor.Editor.TextArea.IsFocused);
            Assert.Null(client.Layer.Text);

            vm.Editor.IsReadOnly = true;                              // 執行中
            Assert.Null(RequestClient(editor));
        }
        finally { window.Close(); }
    });
}
