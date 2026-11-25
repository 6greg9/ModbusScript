using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>編輯器上的自動完成：自動跳出、Tab 確認、Enter 換行、深色樣式（D-045）。</summary>
public class CompletionUiTests
{
    private static async Task Pump()
    {
        for (int i = 0; i < 3; i++)
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static (Window window, ScriptEditor editor) Show(Infrastructure.AppSchedulers s, string text)
    {
        var vm = new EditorViewModel(new ScriptCheckService(), s);
        vm.Load(text);
        var editor = new ScriptEditor { ViewModel = vm };
        var window = new Window
        {
            Content = editor, Width = 700, Height = 400,
            Left = -20000, Top = -20000, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        window.Show();
        editor.Editor.CaretOffset = editor.Editor.Document.TextLength;
        return (window, editor);
    }

    private static void Type(ScriptEditor editor, string text)
    {
        foreach (var c in text) editor.Editor.TextArea.PerformTextInput(c.ToString());
    }

    /// <summary>模擬按鍵：先送 PreviewKeyDown（補全視窗在這裡攔截），回傳是否被處理。</summary>
    private static bool Press(ScriptEditor editor, Key key)
    {
        var area = editor.Editor.TextArea;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(area)!, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        area.RaiseEvent(args);
        return args.Handled;
    }

    private static List<string> Shown(ScriptEditor editor) =>
        editor.CompletionPopup?.Items.Select(i => i.Text).ToList() ?? [];

    private const string Head = "connect tcp \"h\"\n";

    [Fact]
    public void TypingOpens_Filters_AndTabInserts() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "w");
            Assert.NotNull(editor.CompletionPopup);
            Assert.Equal("wait", Shown(editor)[0]);

            Type(editor, "ai");
            Assert.Equal(new[] { "wait" }, Shown(editor));

            Type(editor, "t");                                  // 唯一的候選已經打完：關閉
            Assert.Null(editor.CompletionPopup);

            editor.Editor.Document.Text = Head;
            editor.Editor.CaretOffset = Head.Length;
            Type(editor, "rep");
            Assert.True(Press(editor, Key.Tab));                // Tab 確認
            await Pump();
            Assert.Null(editor.CompletionPopup);
            Assert.Equal(Head + "repeat", editor.Editor.Document.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Enter_ClosesList_AndIsLeftForNewline() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "de");
            Assert.NotNull(editor.CompletionPopup);
            Assert.False(Press(editor, Key.Enter));             // 沒有被清單吃掉，編輯器會照常換行
            await Pump();
            Assert.Null(editor.CompletionPopup);
            Assert.Equal(Head + "de", editor.Editor.Document.Text);   // 沒有插入候選
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SpaceAfterOption_OpensKeys_NonWordCharCloses() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "option ");
            Assert.Equal(new[] { "byteorder", "addressing", "write_mode", "wait_every", "ascii_order" }, Shown(editor));
            Type(editor, "byteorder");
            Assert.Null(editor.CompletionPopup);                // 已經打完
            Type(editor, " = ");
            Assert.Equal(new[] { "ABCD", "CDAB", "BADC", "DCBA" }, Shown(editor));

            Type(editor, "C");
            Assert.Equal(new[] { "CDAB", "ABCD", "BADC", "DCBA" }, Shown(editor));   // 前綴相符在前，其次是包含
            Type(editor, " ");                                   // 非名稱字元：關閉，不插入
            await Pump();
            Assert.Null(editor.CompletionPopup);
            Assert.EndsWith("option byteorder = C ", editor.Editor.Document.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ColonAfterAddress_OpensTypes() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "let t = hr[4]:");
            Assert.Equal(new[] { "u16", "i16", "u32", "i32", "f32", "f64", "ascii" }, Shown(editor));
            Type(editor, "f");
            Assert.True(Press(editor, Key.Tab));
            await Pump();
            Assert.EndsWith("hr[4]:f32", editor.Editor.Document.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NoAutoOpen_InCommentsMidWordOrReadOnly_CtrlSpaceForces() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "// w");
            Assert.Null(editor.CompletionPopup);

            editor.Editor.Document.Text = Head + "de";
            editor.Editor.CaretOffset = editor.Editor.Document.TextLength;
            Type(editor, "l");                                   // 單字中間（按過 Esc 之後繼續打）不自動跳出
            Assert.Null(editor.CompletionPopup);

            editor.Editor.Document.Text = Head;
            editor.Editor.CaretOffset = Head.Length;
            editor.ShowCompletion(explicitRequest: true);        // Ctrl+Space 呼叫的就是這個
            Assert.Contains("connect", Shown(editor));
            editor.CompletionPopup!.Close();
            await Pump();

            editor.Editor.IsReadOnly = true;                     // 執行中
            editor.ShowCompletion(explicitRequest: true);
            Assert.Null(editor.CompletionPopup);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DarkTheme_ListUsesThemeColors() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "w");
            var popup = editor.CompletionPopup!;
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            popup.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(
                new Uri("/ModScript.Ui;component/Themes/Colors.Dark.xaml", UriKind.Relative)));
            popup.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(
                new Uri("/ModScript.Ui;component/Themes/Theme.xaml", UriKind.Relative)));
            await Pump();

            var dark = popup.Resources;
            Assert.Equal(((SolidColorBrush)dark["PanelBack"]).Color, ((SolidColorBrush)popup.Background).Color);
            Assert.Equal(((SolidColorBrush)dark["PanelBorder"]).Color, ((SolidColorBrush)popup.BorderBrush).Color);

            // 選中的第一列畫成主題的 ListSelected（不是系統的淺藍）
            var list = popup.CompletionList.ListBox;
            var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
            var bmp = new RenderTargetBitmap((int)item.ActualWidth, (int)item.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(item);
            var px = new byte[4];
            bmp.CopyPixels(new Int32Rect((int)item.ActualWidth / 2, (int)item.ActualHeight / 2, 1, 1), px, 4, 0);
            Assert.Equal(((SolidColorBrush)dark["ListSelected"]).Color, Color.FromRgb(px[2], px[1], px[0]));        }
        finally { window.Close(); }
    });
}
