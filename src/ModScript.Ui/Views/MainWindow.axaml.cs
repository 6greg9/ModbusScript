using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ModScript.Ui.Docking;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views.Panes;

namespace ModScript.Ui.Views;

public partial class MainWindow : Window
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private bool _closeConfirmed;
    private bool _confirmingClose;
    private MainDockFactory? _dock;
    private IDisposable? _dockBinding;

    public MainWindow()
    {
        InitializeComponent();

        KeyBindings.Add(new KeyBinding { Command = new ActionCommand(() => ActiveEditor?.Editor.ToggleBreakpointAtCaret()), Gesture = new KeyGesture(Key.F9) });
        KeyBindings.Add(new KeyBinding { Command = new ActionCommand(FormatAtCaret), Gesture = new KeyGesture(Key.F, KeyModifiers.Control | KeyModifiers.Shift) });
        Loaded += (_, _) => ActiveEditor?.Editor.Editor.TextArea.Focus();
    }

    public MainWindow(MainViewModel vm) : this()
    {
        DataContext = vm;
        _dock = new MainDockFactory(vm);
        var layout = _dock.CreateLayout();
        _dock.InitLayout(layout);
        MainDock.Factory = _dock;
        MainDock.Layout = layout;
        _dockBinding = _dock.Bind();
        Closed += (_, _) => _dockBinding?.Dispose();
    }

    /// <summary>停靠版面（測試用）。</summary>
    internal MainDockFactory? Dock => _dock;

    /// <summary>目前顯示中的編輯器面板；Dock 移動面板時會換成新的一個。</summary>
    internal EditorPane? ActiveEditor { get; private set; }

    internal void AttachEditor(EditorPane pane)
    {
        if (ActiveEditor is { } old) old.Editor.CaretMoved -= OnCaretMoved;
        ActiveEditor = pane;
        pane.Editor.CaretMoved += OnCaretMoved;
        OnCaretMoved(pane.Editor, EventArgs.Empty);
    }

    internal void DetachEditor(EditorPane pane)
    {
        if (ActiveEditor != pane) return;
        pane.Editor.CaretMoved -= OnCaretMoved;
        ActiveEditor = null;
    }

    private void OnCaretMoved(object? sender, EventArgs e)
    {
        if (ActiveEditor is { } p) CaretText.Text = $"行 {p.Editor.CaretLine}，欄 {p.Editor.CaretColumn}";
    }

    /// <summary>格式化並讓游標停在對應的行（VM 不知道游標位置，由 View 傳入）。</summary>
    private void FormatAtCaret()
    {
        var caret = ActiveEditor?.Editor.CaretLine;
        if (ViewModel?.FormatCommand is { } format && format.CanExecute(caret))
            format.Execute(caret);
        ActiveEditor?.Editor.Editor.TextArea.Focus();
    }

    private void OnFormatClick(object? sender, RoutedEventArgs e) => FormatAtCaret();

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
