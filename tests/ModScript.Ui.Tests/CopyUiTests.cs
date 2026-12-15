using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using ModScript.Language;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views;
using ModScript.Ui.Views.Panes;
using static ModScript.Ui.Tests.Events;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>複製：編輯器右鍵選單，輸出、封包、問題清單的多選複製。</summary>
public class CopyUiTests
{
    // ───────────── 複製的文字格式 ─────────────

    [Fact]
    public void OutputText_OnlyGivenEntries_InOrder()
    {
        var log = new OutputLog();
        log.Add(OutputKind.Info, "開始執行", time: At(0));
        log.Add(OutputKind.Log, "第一行", 3, At(10));
        log.Add(OutputKind.Log, "兩行\n訊息", 4, At(20));
        var text = OutputLog.ToText([log.Entries[0], log.Entries[2]]);
        var lines = text.Split("\r\n");
        Assert.Equal(4, lines.Length);                          // 3 行 + 最後的空字串
        Assert.EndsWith("開始執行", lines[0]);
        Assert.Contains("L4", lines[1]);
        Assert.EndsWith("兩行", lines[1]);
        Assert.Equal("訊息", lines[2].Trim());
        Assert.DoesNotContain("第一行", text);
        Assert.Equal(log.ToText(), OutputLog.ToText(log.Entries));
    }

    [Fact]
    public void PacketText_HeaderAndAllTransactions_IncludingCollapsedPolls()
    {
        var log = new PacketLog { LineText = l => $"wait hr[0] == {l}" };
        log.Apply(Started());
        log.Apply(Enter(5));
        log.Apply(Tx(5, 10, 0x01, 0x03));
        log.Apply(Rx(5, 13, 0x01, 0x03, 0x02));
        log.Apply(Wait(5, 1, "0"));
        log.Apply(Tx(5, 110, 0x01, 0x03));
        log.Apply(Rx(5, 113, 0x01, 0x03, 0x02));
        log.Apply(Wait(5, 2, "1"));
        var g = Assert.Single(log.Groups);
        Assert.False(g.ShowTransactions);                       // 收合中：複製仍然包含輪詢封包
        var lines = g.ToText().Split("\r\n");
        Assert.Equal("L5  0.010s  wait hr[0] == 5  " + g.Summary, lines[0]);
        Assert.Equal("    TX " + g.Transactions[0].TxHex, lines[1]);
        Assert.Equal("    RX " + g.Transactions[0].RxHex + "  (3 ms)", lines[2]);
        Assert.Equal(6, lines.Length);                          // 標題 + 2 × (TX + RX) + 結尾
    }

    [Fact]
    public void ProblemText_LikeCli()
    {
        var items = new[]
        {
            new ProblemItem(Severity.Error, "MS1101", "未宣告的變數 'x'", 3, 7),
            new ProblemItem(Severity.Warning, "MS2003", "變數 'y' 宣告了但沒有使用", 5, 5),
        };
        Assert.Equal("(3,7): error MS1101: 未宣告的變數 'x'\r\n(5,5): warning MS2003: 變數 'y' 宣告了但沒有使用\r\n",
            ProblemItem.ToText(items));
    }

    // ───────────── 清單 ─────────────

    private static async Task<T> FindAny<T>(Window window) where T : Control
    {
        T? found = null;
        await WaitUntil(() => (found = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<T>().FirstOrDefault()) is not null);
        return found!;
    }

    private static async Task<string?> ClipboardText(Window window) =>
        await TopLevel.GetTopLevel(window)!.Clipboard!.TryGetTextAsync();

    [Fact]
    public Task OutputList_MultiSelect_CopiesSelectedInListOrder_CtrlC_AndCopyAll() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            vm.Output.Log.Add(OutputKind.Log, "甲", 1, At(0));
            vm.Output.Log.Add(OutputKind.Log, "乙", 2, At(1));
            vm.Output.Log.Add(OutputKind.Log, "丙", 3, At(2));
            var pane = await FindAny<OutputPane>(window);
            var list = await Find<ListBox>(window, "OutputList");
            Assert.Equal(SelectionMode.Multiple, list.SelectionMode);

            list.SelectedItems!.Add(vm.Output.Entries[^1]);       // 先點後面的
            list.SelectedItems.Add(vm.Output.Entries[^3]);
            await pane.Copy.CopySelectedAsync();
            var text = await ClipboardText(window);
            Assert.Equal(OutputLog.ToText([vm.Output.Entries[^3], vm.Output.Entries[^1]]), text);

            await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync("x");
            list.SelectedItems.Clear();
            list.SelectedItems.Add(vm.Output.Entries[^2]);
            list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Control });
            await WaitUntil(() => ClipboardText(window).Result?.Contains("乙") == true);
            Assert.DoesNotContain("甲", await ClipboardText(window));

            await pane.Copy.CopyAllAsync();
            Assert.Equal(vm.Output.Log.ToText(), await ClipboardText(window));

            var menu = Assert.IsType<ContextMenu>(list.ContextMenu);
            Assert.Equal(["複製", "全部複製", "全選"], menu.Items.OfType<MenuItem>().Select(m => (string)m.Header!));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ProblemAndPacketLists_HaveCopyMenus() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            vm.Editor.Load("let x = y\n");
            vm.SelectedBottomTab = MainViewModel.ProblemsTab;
            var problems = await Find<ListBox>(window, "ProblemList");
            await WaitUntil(() => vm.Problems.Items.Count > 0);
            Assert.NotNull(problems.ContextMenu);
            problems.SelectAll();
            var pane = await FindAny<ProblemsPane>(window);
            await pane.Copy.CopySelectedAsync();
            Assert.Contains("error MS1101", await ClipboardText(window));

            vm.SelectedBottomTab = MainViewModel.PacketsTab;
            var packets = await Find<ListBox>(window, "PacketList");
            Assert.Equal(SelectionMode.Multiple, packets.SelectionMode);
            Assert.NotNull(packets.ContextMenu);
        }
        finally { window.Close(); }
    });

    // ───────────── 編輯器 ─────────────

    private static void Click(ContextMenu menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(m => (string)m.Header! == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Fact]
    public Task Editor_ContextMenu_CopyCutPaste_AndReadOnlyDisablesEditing() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        vm.Editor.Load("connect tcp \"127.0.0.1\"\nhr[0] = 1\n");
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            var editor = await Find<ScriptEditor>(window, "ScriptEditor");
            var menu = Assert.IsType<ContextMenu>(editor.Editor.TextArea.ContextMenu);
            Assert.Equal(["剪下", "複製", "貼上", "全選", "切換斷點"], menu.Items.OfType<MenuItem>().Select(m => (string)m.Header!));

            editor.Editor.TextArea.Focus();                           // 右鍵點在編輯器上時，焦點就在這裡
            editor.Editor.Select(0, 7);                               // "connect"
            Click(menu, "複製");
            await WaitUntil(() => ClipboardText(window).Result == "connect");

            editor.Editor.Select(editor.Editor.Document.TextLength, 0);   // 游標移到最後、取消選取
            Click(menu, "貼上");
            await WaitUntil(() => editor.Editor.Document.Text.EndsWith("connect"));

            Click(menu, "全選");
            Assert.Equal(editor.Editor.Document.TextLength, editor.Editor.SelectionLength);

            editor.Editor.CaretOffset = 0;
            Click(menu, "切換斷點");
            Assert.Equal([1], vm.Editor.BreakpointLines);

            vm.Editor.IsReadOnly = true;                              // 執行中
            menu.Open(editor.Editor.TextArea);
            var items = menu.Items.OfType<MenuItem>().ToDictionary(m => (string)m.Header!);
            Assert.False(items["剪下"].IsEnabled);
            Assert.False(items["貼上"].IsEnabled);
            Assert.True(items["複製"].IsEnabled);
            menu.Close();
        }
        finally { window.Close(); }
    });
}
