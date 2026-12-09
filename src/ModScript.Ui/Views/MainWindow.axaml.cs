using System.Collections.Specialized;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Views;

public partial class MainWindow : Window
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private bool _closeConfirmed;
    private bool _confirmingClose;
    private readonly HashSet<ListBox> _pendingScrolls = [];

    public MainWindow()
    {
        InitializeComponent();

        KeyBindings.Add(new KeyBinding { Command = new ActionCommand(ScriptEditor.ToggleBreakpointAtCaret), Gesture = new KeyGesture(Key.F9) });
        KeyBindings.Add(new KeyBinding { Command = new ActionCommand(FormatAtCaret), Gesture = new KeyGesture(Key.F, KeyModifiers.Control | KeyModifiers.Shift) });
        ScriptEditor.CaretMoved += (_, _) => CaretText.Text = $"行 {ScriptEditor.CaretLine}，欄 {ScriptEditor.CaretColumn}";
        Loaded += (_, _) => ScriptEditor.Editor.TextArea.Focus();
    }

    public MainWindow(MainViewModel vm) : this()
    {
        DataContext = vm;
        ((INotifyCollectionChanged)vm.Packets.Groups).CollectionChanged += OnPacketsChanged;
        ((INotifyCollectionChanged)vm.Output.Entries).CollectionChanged += OnOutputChanged;
        Closed += (_, _) =>
        {
            ((INotifyCollectionChanged)vm.Packets.Groups).CollectionChanged -= OnPacketsChanged;
            ((INotifyCollectionChanged)vm.Output.Entries).CollectionChanged -= OnOutputChanged;
            ScriptEditor.ViewModel = null;
        };
    }

    private void OnOutputChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) QueueScrollToEnd(OutputList);
    }

    private void OnPacketsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && ViewModel?.Packets.AutoScroll == true)
            QueueScrollToEnd(PacketList);
    }

    /// <summary>等項目範圍更新後再捲動，合併同一個 dispatcher 週期內的新增。</summary>
    private void QueueScrollToEnd(ListBox list)
    {
        if (!_pendingScrolls.Add(list)) return;
        Dispatcher.UIThread.Post(() =>
        {
            _pendingScrolls.Remove(list);
            if (!list.IsEffectivelyVisible || list.ItemCount == 0) return;
            if (list == PacketList && ViewModel?.Packets.AutoScroll != true) return;
            list.ScrollIntoView(list.ItemCount - 1);
            if (list.Scroll is ScrollViewer scroll) scroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    /// <summary>格式化並讓游標停在對應的行（VM 不知道游標位置，由 View 傳入）。</summary>
    private void FormatAtCaret()
    {
        if (ViewModel?.FormatCommand is { } format && format.CanExecute(ScriptEditor.CaretLine))
            format.Execute(ScriptEditor.CaretLine);
        ScriptEditor.Editor.TextArea.Focus();
    }

    private void OnFormatClick(object? sender, RoutedEventArgs e) => FormatAtCaret();

    private void OnPacketDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: PacketGroup group }) ViewModel?.Packets.GoToCommand.Execute(group);
    }

    private void OnOutputDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (OutputList.SelectedItem is OutputEntry entry) ViewModel?.Output.GoToCommand.Execute(entry);
    }

    private void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ProblemList.SelectedItem is ProblemItem item) ViewModel?.Problems.GoToCommand.Execute(item);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || e.Cancel || ViewModel is not { } vm) return;
        e.Cancel = true;
        if (_confirmingClose) return;

        _confirmingClose = true;
        try
        {
            if (!await vm.ConfirmCloseAsync()) return;
            _closeConfirmed = true;
            Dispatcher.UIThread.Post(Close);
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    private sealed class ActionCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }
}
