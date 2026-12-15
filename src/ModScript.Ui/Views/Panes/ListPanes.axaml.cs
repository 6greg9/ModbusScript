using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ModScript.Ui.Core.Models;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Views.Panes;

public partial class OutputPane : UserControl
{
    private PaneScroll? _scroll;

    public OutputPane() => InitializeComponent();

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is { } vm) _scroll = new PaneScroll(OutputList, (INotifyCollectionChanged)vm.Output.Entries, () => true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _scroll?.Dispose();
        _scroll = null;
    }

    private void OnOutputDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (OutputList.SelectedItem is OutputEntry entry) ViewModel?.Output.GoToCommand.Execute(entry);
    }
}

public partial class PacketsPane : UserControl
{
    private PaneScroll? _scroll;

    public PacketsPane() => InitializeComponent();

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is { } vm)
            _scroll = new PaneScroll(PacketList, (INotifyCollectionChanged)vm.Packets.Groups, () => vm.Packets.AutoScroll);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _scroll?.Dispose();
        _scroll = null;
    }

    private void OnPacketDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: PacketGroup group }) ViewModel?.Packets.GoToCommand.Execute(group);
    }
}

public partial class ProblemsPane : UserControl
{
    public ProblemsPane() => InitializeComponent();

    private void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ProblemList.SelectedItem is ProblemItem item) (DataContext as MainViewModel)?.Problems.GoToCommand.Execute(item);
    }
}
