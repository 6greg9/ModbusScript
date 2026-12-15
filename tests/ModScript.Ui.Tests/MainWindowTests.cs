using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Editor;
using ModScript.Ui.Infrastructure;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

public class MainWindowTests
{
    [Fact]
    public Task GutterAndShortcuts_ControlSimulatedExecution() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        vm.Editor.Load("connect tcp \"127.0.0.1\"\nhr[0] = 1\nhr[0] = 2\n");
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            var editor = await Find<ScriptEditor>(window, "ScriptEditor");
            editor.Editor.TextArea.Focus();
            await WaitUntil(() => editor.Editor.TextArea.TextView.VisualLinesValid);

            var view = editor.Editor.TextArea.TextView;
            var margin = editor.Editor.TextArea.LeftMargins.OfType<BreakpointMargin>().Single();
            var y = view.GetVisualTopByDocumentLine(2) - view.VerticalOffset + view.DefaultLineHeight / 2;
            var point = margin.TranslatePoint(new Point(10, y), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(new[] { 2 }, vm.Editor.BreakpointLines);

            editor.Editor.CaretOffset = vm.Editor.Document.GetLineByNumber(3).Offset;
            window.KeyPressQwerty(PhysicalKey.F9, RawInputModifiers.None);
            Assert.Equal(new[] { 2, 3 }, vm.Editor.BreakpointLines);

            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            await WaitUntil(() => vm.RunState == RunState.Paused && vm.Editor.Tracker.PausedLine == 2);
            Assert.Equal(0, fixture.Transports.Device.HoldingRegisters[0]);

            window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.None);
            await WaitUntil(() => vm.Editor.Tracker.PausedLine == 3);
            Assert.Equal(1, fixture.Transports.Device.HoldingRegisters[0]);

            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.Shift);
            await WaitUntil(() => vm.RunState == RunState.Idle);
            Assert.Equal("已停止", vm.StateText);
        }
        finally
        {
            await fixture.Run.StopAndWaitAsync();
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    [Fact]
    public Task PacketAndOutputPanels_ScrollToNewestRow() => OnDispatcher(async s =>
    {
        var fixture = VmFixture.Create(s);
        using var vm = fixture.Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            for (var line = 1; line <= 80; line++)
            {
                vm.ApplyBatch([Events.Enter(line), Events.Tx(line, line, 0), Events.Rx(line, line, 0), Events.Exit(line)]);
                vm.Output.Log.Add(OutputKind.Log, $"輸出 {line}");
            }

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await AssertLastRowVisible(await Find<ListBox>(window, "OutputList"));

            // 封包在另一個分頁（D-053）：沒顯示時新增的封包，切過去時捲到最新一筆
            vm.SelectedBottomTab = MainViewModel.PacketsTab;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await AssertLastRowVisible(await Find<ListBox>(window, "PacketList"));

            // 切回輸出：封包分頁顯示時新增的輸出也捲到最新
            for (var line = 81; line <= 120; line++) vm.Output.Log.Add(OutputKind.Log, $"輸出 {line}");
            vm.SelectedBottomTab = MainViewModel.OutputTab;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await AssertLastRowVisible(await Find<ListBox>(window, "OutputList"));
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    [Fact]
    public Task Layout_SidePanelReserved_PacketsInBottomTabs() => OnDispatcher(async s =>
    {
        using var vm = VmFixture.Create(s).Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false, Width = 1440, Height = 900 };
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            // D-053：編輯器右邊保留一欄；封包是下方的第二個分頁
            var side = await Find<Border>(window, "SidePanel");
            var editor = await Find<ScriptEditor>(window, "ScriptEditor");
            Assert.True(side.IsVisible);
            await WaitUntil(() => side.Bounds.Width > 200 && editor.Bounds.Width > 0);   // Dock 版面排好之後
            var sideLeft = side.TranslatePoint(new Point(0, 0), window)!.Value.X;
            var editorRight = editor.TranslatePoint(new Point(editor.Bounds.Width, 0), window)!.Value.X;
            Assert.True(sideLeft > editorRight);

            // 下方分頁：輸出 · 封包 · 問題，順序和 MainViewModel 的分頁索引一致
            var dock = window.Dock!;
            var bottom = Assert.IsAssignableFrom<Dock.Model.Controls.IToolDock>(dock.Packets.Owner);
            Assert.Equal(new[] { "輸出", "封包", "問題" }, bottom.VisibleDockables!.Select(d => d.Title));

            // 選分頁 ↔ 啟用的面板雙向同步
            vm.SelectedBottomTab = MainViewModel.ProblemsTab;
            Assert.Same(dock.Problems, bottom.ActiveDockable);
            dock.SetActiveDockable(dock.Packets);
            Assert.Equal(MainViewModel.PacketsTab, vm.SelectedBottomTab);
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    [Fact]
    public Task EditorMovedToAnotherDock_KeepsEditorBehavior() => OnDispatcher(async s =>
    {
        using var vm = VmFixture.Create(s).Vm;
        vm.Editor.Load("connect tcp \"127.0.0.1\"\nhr[0] = 1\nhr[0] = 2\n");
        var window = new MainWindow(vm) { ShowInTaskbar = false, Width = 1440, Height = 900 };
        window.Show();
        try
        {
            var before = await Find<ScriptEditor>(window, "ScriptEditor");
            Assert.Same(vm.Editor, before.ViewModel);

            // Dock 試用：把編輯器拖到右邊那一欄，面板會重新建立
            var dock = window.Dock!;
            var side = Assert.IsAssignableFrom<Dock.Model.Core.IDock>(dock.Side.Owner);
            dock.MoveDockable(Assert.IsAssignableFrom<Dock.Model.Core.IDock>(dock.Editor.Owner), side, dock.Editor, dock.Side);
            dock.SetActiveDockable(dock.Editor);
            // Dock 會沿用同一個編輯器控制項（也可能重建）；不論哪一種，都要在右邊那一欄、接著同一個 VM
            ScriptEditor? after = null;
            await WaitUntil(() => (after = window.ActiveEditor?.Editor) is { IsEffectivelyVisible: true } ed
                && ed.TranslatePoint(new Point(0, 0), window) is { X: > 700 });
            Assert.Same(vm.Editor, after!.ViewModel);
            if (after != before) Assert.Null(before.ViewModel);   // 重建時舊的要解開，不會重複繪製或收事件

            // F9 與狀態列的游標位置跟著目前的編輯器
            await WaitUntil(() => after.Editor.TextArea.TextView.VisualLinesValid);
            after.Editor.TextArea.Focus();
            after.Editor.CaretOffset = vm.Editor.Document.GetLineByNumber(3).Offset;
            window.KeyPressQwerty(PhysicalKey.F9, RawInputModifiers.None);
            Assert.Equal(new[] { 3 }, vm.Editor.BreakpointLines);
            Assert.Equal("行 3，欄 1", (await Find<TextBlock>(window, "CaretText")).Text);
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    /// <summary>等面板捲到最新一筆（Dock 會在面板顯示後才建立清單，捲動排在之後）。</summary>
    private static async Task AssertLastRowVisible(ListBox list)
    {
        await WaitUntil(() => list.ItemCount > 0 && list.ContainerFromIndex(list.ItemCount - 1) is not null);
        var viewport = Assert.IsType<ScrollViewer>(list.Scroll);
        Assert.InRange(viewport.Extent.Height - viewport.Viewport.Height - viewport.Offset.Y, 0, 1);
    }

    [Fact]
    public Task SaveConfirmation_EscapeCancelsAndButtonDiscards() => OnDispatcher(async _ =>
    {
        var window = new Window { ShowInTaskbar = false };
        window.Show();
        try
        {
            var dialogs = new DialogService(() => window);
            var rejected = dialogs.AskSaveChangesAsync("script.mbs");
            var dialog = Assert.Single(window.OwnedWindows);
            dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.Equal(SaveChoice.Cancel, await rejected);

            var accepted = dialogs.AskSaveChangesAsync("script.mbs");
            dialog = Assert.Single(window.OwnedWindows);
            var content = Assert.IsType<StackPanel>(dialog.Content);
            var buttons = Assert.IsType<StackPanel>(content.Children[1]);
            var discard = Assert.IsType<Button>(buttons.Children[1]);
            discard.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SaveChoice.Discard, await accepted);
        }
        finally { window.Close(); }
    });
}
