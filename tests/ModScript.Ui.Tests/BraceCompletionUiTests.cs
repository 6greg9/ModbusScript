using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>打 { 自動補上 }：Enter 展開、跳過自動補上的 }、Backspace 一起刪、字串與註解裡不補。</summary>
public class BraceCompletionUiTests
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
        var window = new Window { Content = editor, Width = 700, Height = 400, ShowInTaskbar = false };
        window.Show();
        editor.Editor.TextArea.Focus();
        editor.Editor.CaretOffset = editor.Editor.Document.TextLength;
        return (window, editor);
    }

    private static async Task Type(Window window, string text)
    {
        foreach (var c in text) window.KeyTextInput(c.ToString());
        await Pump();
    }

    private static async Task Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        await Pump();
    }

    /// <summary>文件內容，游標位置以 ▌ 標出。</summary>
    private static string State(ScriptEditor editor) =>
        editor.Editor.Document.Text.Insert(editor.Editor.CaretOffset, "▌").Replace("\r\n", "\n");

    [Fact]
    public Task OpenBrace_AddsClose_EnterExpands_AndUndoRemovesBoth() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, "let i = 0\n    loop ");
        try
        {
            await Type(window, "{");
            Assert.Equal("let i = 0\n    loop {▌}", State(editor));

            await Press(window, PhysicalKey.Enter);
            Assert.Equal("let i = 0\n    loop {\n        ▌\n    }", State(editor));   // 依這一行的縮排

            await Type(window, "i = i + 1");
            Assert.Equal("let i = 0\n    loop {\n        i = i + 1▌\n    }", State(editor));

            editor.Editor.Document.Text = "loop ";
            editor.Editor.CaretOffset = 5;
            await Type(window, "{");
            editor.Editor.Undo();                                          // 一次 Ctrl+Z：{ 和 } 一起拿掉
            Assert.Equal("loop ", editor.Editor.Document.Text);
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task TypingClose_SkipsAutoClosed_ButNotExisting() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, "if true ");
        try
        {
            await Type(window, "{}");
            Assert.Equal("if true {}▌", State(editor));                    // 沒有變成 {}}

            editor.Editor.Document.Text = "if true {\n}";                  // 手打的 }：照常插入
            editor.Editor.CaretOffset = 9;
            await Type(window, "}");
            Assert.Equal("if true {}▌\n}", State(editor));
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Fact]
    public Task Backspace_RemovesAutoClosedPair_Only() => OnDispatcher(async s =>
    {
        var (window, editor) = Show(s, "loop ");
        try
        {
            await Type(window, "{");
            await Press(window, PhysicalKey.Backspace);
            Assert.Equal("loop ▌", State(editor));

            editor.Editor.Document.Text = "loop {}";                       // 不是自動補上的：只刪 {
            editor.Editor.CaretOffset = 6;
            await Press(window, PhysicalKey.Backspace);
            Assert.Equal("loop ▌}", State(editor));
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Theory]
    [InlineData("log \"count ", "log \"count {▌")]        // 字串裡（插值）不補
    [InlineData("// loop ", "// loop {▌")]              // 註解
    [InlineData("# loop ", "# loop {▌")]
    [InlineData("loop ▌abc", "loop {▌abc")]             // 後面緊接著文字
    public Task NoAutoClose_InStringCommentOrBeforeText(string before, string expected) => OnDispatcher(async s =>
    {
        var caret = before.IndexOf('▌');
        var text = before.Replace("▌", "");
        var (window, editor) = Show(s, text);
        try
        {
            editor.Editor.CaretOffset = caret < 0 ? text.Length : caret;
            await Type(window, "{");
            Assert.Equal(expected, State(editor));
        }
        finally { window.Close(); editor.ViewModel?.Dispose(); }
    });

    [Theory]
    [InlineData("loop ", true)]
    [InlineData("log \"a\" ", true)]
    [InlineData("log \"a\\\" ", false)]   // 跳脫的 " 不結束字串
    [InlineData("log \"a ", false)]
    [InlineData("hr[0] = 1 // ", false)]
    [InlineData("log \"// \" ", true)]   // 字串裡的 // 不是註解
    public void IsCode(string line, bool expected) => Assert.Equal(expected, BraceCompletion.IsCode(line));
}
