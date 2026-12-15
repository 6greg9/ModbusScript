using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace ModScript.Ui.Views.Panes;

/// <summary>
/// 輸出、封包、問題清單的複製：可以多選（Ctrl / Shift + 點選、Ctrl+A），
/// Ctrl+C 或右鍵「複製」複製選取的項目，右鍵「全部複製」複製整個清單。
/// 文字格式由各項目的 ToText 決定（Ui.Core / ViewModel）。
/// </summary>
internal sealed class ListCopy
{
    private readonly ListBox _list;
    private readonly Func<IEnumerable<object>, string> _format;

    private ListCopy(ListBox list, Func<IEnumerable<object>, string> format)
    {
        _list = list;
        _format = format;
        list.SelectionMode = SelectionMode.Multiple;

        var copy = new MenuItem { Header = "複製", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        copy.Click += async (_, _) => await CopySelectedAsync();
        var copyAll = new MenuItem { Header = "全部複製" };
        copyAll.Click += async (_, _) => await CopyAllAsync();
        var selectAll = new MenuItem { Header = "全選", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        selectAll.Click += (_, _) => list.SelectAll();
        var menu = new ContextMenu { ItemsSource = new object[] { copy, copyAll, new Separator(), selectAll } };
        void Refresh()
        {
            copy.IsEnabled = list.SelectedItems?.Count > 0;
            copyAll.IsEnabled = selectAll.IsEnabled = list.ItemCount > 0;
        }
        menu.Opening += (_, _) => Refresh();   // 右鍵開啟
        menu.Opened += (_, _) => Refresh();    // 程式呼叫 Open() 時沒有 Opening
        list.ContextMenu = menu;
        list.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>給清單加上複製功能。<paramref name="format"/> 把項目（依清單順序）轉成文字。</summary>
    public static ListCopy Attach(ListBox list, Func<IEnumerable<object>, string> format) => new(list, format);

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            await CopySelectedAsync();
        }
    }

    /// <summary>複製選取的項目；依清單中的順序，不是點選的順序。沒有選取時不動剪貼簿。</summary>
    public Task CopySelectedAsync()
    {
        var selected = _list.SelectedItems?.Cast<object>().ToHashSet() ?? [];
        if (selected.Count == 0) return Task.CompletedTask;
        return SetTextAsync(_format(_list.Items.Cast<object>().Where(selected.Contains)));
    }

    public Task CopyAllAsync() =>
        _list.ItemCount == 0 ? Task.CompletedTask : SetTextAsync(_format(_list.Items.Cast<object>()));

    private Task SetTextAsync(string text) =>
        TopLevel.GetTopLevel(_list)?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;
}
