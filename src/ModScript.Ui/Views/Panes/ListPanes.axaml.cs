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

    public OutputPane()
    {
        InitializeComponent();
        Copy = ListCopy.Attach(OutputList, items => OutputLog.ToText(items.Cast<OutputEntry>()));
    }

    internal ListCopy Copy { get; }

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
        if ((e.Source as Control)?.DataContext is OutputEntry entry) ViewModel?.Output.GoToCommand.Execute(entry);
    }
}

public partial class PacketsPane : UserControl
{
    private PaneScroll? _scroll;

    public PacketsPane()
    {
        InitializeComponent();
        Copy = ListCopy.Attach(PacketList, items => PacketGroup.ToText(items.Cast<PacketGroup>()));
    }

    internal ListCopy Copy { get; }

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
    public ProblemsPane()
    {
        InitializeComponent();
        Copy = ListCopy.Attach(ProblemList, items => ProblemItem.ToText(items.Cast<ProblemItem>()));
    }

    internal ListCopy Copy { get; }

    private void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is ProblemItem item) (DataContext as MainViewModel)?.Problems.GoToCommand.Execute(item);
    }
}
