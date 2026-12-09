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
            var editor = window.FindControl<ScriptEditor>("ScriptEditor")!;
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
            AssertLastRowVisible(window.FindControl<ListBox>("PacketList")!);
            AssertLastRowVisible(window.FindControl<ListBox>("OutputList")!);
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    private static void AssertLastRowVisible(ListBox list)
    {
        var last = list.ContainerFromIndex(list.ItemCount - 1);
        Assert.NotNull(last);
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
