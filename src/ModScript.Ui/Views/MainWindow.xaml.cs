using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _closeConfirmed;
    private bool _scrollQueued;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        InputBindings.Add(new KeyBinding(new ActionCommand(ScriptEditor.ToggleBreakpointAtCaret), Key.F9, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new ActionCommand(FormatAtCaret), Key.F, ModifierKeys.Control | ModifierKeys.Shift));
        ScriptEditor.CaretMoved += (_, _) => CaretText.Text = $"行 {ScriptEditor.CaretLine}，欄 {ScriptEditor.CaretColumn}";
        ((INotifyCollectionChanged)vm.Packets.Groups).CollectionChanged += OnPacketsChanged;
        ((INotifyCollectionChanged)vm.Output.Entries).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && OutputList.Items.Count > 0)
                OutputList.ScrollIntoView(OutputList.Items[^1]);
        };
        Loaded += (_, _) => ScriptEditor.Editor.Focus();
    }

    /// <summary>新的封包群組加入時捲到最底（同一個 dispatcher 週期只捲一次）。</summary>
    private void OnPacketsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_vm.Packets.AutoScroll || e.Action != NotifyCollectionChangedAction.Add || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollQueued = false;
            if (PacketList.Items.Count > 0) PacketList.ScrollIntoView(PacketList.Items[^1]);
        });
    }

    /// <summary>格式化並讓游標停在對應的行（VM 不知道游標位置，由 View 傳入）。</summary>
    private void FormatAtCaret()
    {
        if (_vm.FormatCommand.CanExecute(ScriptEditor.CaretLine)) _vm.FormatCommand.Execute(ScriptEditor.CaretLine);
        ScriptEditor.Editor.Focus();
    }

    private void OnFormatClick(object sender, RoutedEventArgs e) => FormatAtCaret();

    private void OnOutputDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OutputList.SelectedItem is OutputEntry entry) _vm.Output.GoToCommand.Execute(entry);
    }

    private void OnProblemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProblemList.SelectedItem is ProblemItem item) _vm.Problems.GoToCommand.Execute(item);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeConfirmed) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (await _vm.ConfirmCloseAsync())
        {
            _closeConfirmed = true;
            await Dispatcher.BeginInvoke(Close);
        }
    }

    private sealed class ActionCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }
}
