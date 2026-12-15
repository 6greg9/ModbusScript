using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ModScript.Ui.Views.Panes;

/// <summary>
/// 清單面板捲到最新一筆：項目新增時、面板顯示（掛上視覺樹）時。
/// Dock 切換分頁時面板會重新掛上，所以切過去就是最新一筆（D-053）。
/// </summary>
internal sealed class PaneScroll : IDisposable
{
    private readonly ListBox _list;
    private readonly INotifyCollectionChanged _items;
    private readonly Func<bool> _enabled;
    private bool _pending;

    public PaneScroll(ListBox list, INotifyCollectionChanged items, Func<bool> enabled)
    {
        (_list, _items, _enabled) = (list, items, enabled);
        _items.CollectionChanged += OnChanged;
        Queue();
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) Queue();
    }

    /// <summary>等項目範圍更新後再捲動，合併同一個 dispatcher 週期內的新增。</summary>
    public void Queue()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pending = false;
            if (!_enabled() || !_list.IsEffectivelyVisible || _list.ItemCount == 0) return;
            _list.ScrollIntoView(_list.ItemCount - 1);
            if (_list.Scroll is ScrollViewer scroll) scroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    public void Dispose() => _items.CollectionChanged -= OnChanged;
}
