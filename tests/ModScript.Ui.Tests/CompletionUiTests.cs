using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static (Window window, ScriptEditor editor) Show(Infrastructure.AppSchedulers s, string text)
    {
        var vm = new EditorViewModel(new ScriptCheckService(), s);
        vm.Load(text);
        var editor = new ScriptEditor { ViewModel = vm };
        var window = new Window
        {
            Content = editor, Width = 700, Height = 400,
            ShowInTaskbar = false,
        };
        window.Show();
        editor.Editor.TextArea.Focus();
        editor.Editor.CaretOffset = editor.Editor.Document.TextLength;
        return (window, editor);
    }

    private static void Type(ScriptEditor editor, string text)
    {
        foreach (var c in text) editor.Editor.TextArea.PerformTextInput(c.ToString());
    }

    private static List<string> Shown(ScriptEditor editor) =>
        editor.CompletionPopup?.Items.Select(i => i.Text).ToList() ?? [];

    private const string Head = "connect tcp \"h\"\n";

    [Fact]
    public Task TypingOpens_Filters_AndTabInserts() => OnDispatcher(async s =>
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
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);                // Tab 確認
            await Pump();
            Assert.Null(editor.CompletionPopup);
            Assert.Equal(Head + "repeat", editor.Editor.Document.Text);
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task Enter_ClosesList_AndIsLeftForNewline() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "de");
            Assert.NotNull(editor.CompletionPopup);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Pump();
            Assert.Null(editor.CompletionPopup);
            Assert.Equal(Head + "de\n", editor.Editor.Document.Text.Replace("\r\n", "\n"));
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task SpaceAfterOption_OpensKeys_NonWordCharCloses() => OnDispatcher(async s =>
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
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task ColonAfterAddress_OpensTypes() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            Type(editor, "let t = hr[4]:");
            Assert.Equal(new[] { "u16", "i16", "u32", "i32", "f32", "f64", "ascii" }, Shown(editor));
            Type(editor, "f");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            await Pump();
            Assert.EndsWith("hr[4]:f32", editor.Editor.Document.Text);
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task NoAutoOpen_InCommentsMidWordOrReadOnly_CtrlSpaceForces() => OnDispatcher(async s =>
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
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.Control);
            Assert.Contains("connect", Shown(editor));
            editor.CompletionPopup!.Hide();
            await Pump();

            editor.Editor.IsReadOnly = true;                     // 執行中
            editor.ShowCompletion(explicitRequest: true);
            Assert.Null(editor.CompletionPopup);
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task DarkTheme_ListUsesThemeColors() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, Head);
        try
        {
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Type(editor, "w");
            var popup = editor.CompletionPopup!;
            await Pump();

            Color ThemeColor(string key)
            {
                Assert.True(window.TryFindResource(key, ThemeVariant.Dark, out var value));
                return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
            }
            var list = popup.CompletionList.ListBox;
            Assert.Equal(ThemeColor("PanelBack"), Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color);
            Assert.Equal(ThemeColor("PanelBorder"), Assert.IsAssignableFrom<ISolidColorBrush>(list.BorderBrush).Color);

            var item = list.ContainerFromIndex(0)!;
            var presenter = item.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(c => c.Name == "PART_ContentPresenter" && c.TemplatedParent == item);
            Assert.Equal(ThemeColor("ListSelected"), Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });
}
