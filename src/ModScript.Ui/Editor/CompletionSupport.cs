using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ModScript.Language.Completion;

namespace ModScript.Ui.Editor;

/// <summary>AvalonEdit 的一個候選：顯示文字與種類標籤，說明顯示在 ToolTip（D-045）。</summary>
internal sealed class ScriptCompletionData(CompletionItem item) : ICompletionData
{
    public const double ItemWidth = 280;
    private object? _content;

    public CompletionItem Item { get; } = item;
    public string Text => Item.Text;
    public ImageSource? Image => null;
    public double Priority => 0;
    public object Description => Item.Description;

    public object Content => _content ??= BuildContent();

    private UIElement BuildContent()
    {
        // AvalonEdit 把內容放在水平 StackPanel 裡，不會撐滿：用固定寬度讓種類標籤靠右
        var grid = new Grid { Width = ItemWidth, Margin = new Thickness(6, 2, 6, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock { Text = Item.Text, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");

        var kind = new TextBlock
        {
            Text = KindLabel(Item.Kind), FontSize = 11, Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        kind.SetResourceReference(TextBlock.ForegroundProperty, "MutedText");
        Grid.SetColumn(kind, 1);

        grid.Children.Add(name);
        grid.Children.Add(kind);
        return grid;
    }

    public static string KindLabel(CompletionKind kind) => kind switch
    {
        CompletionKind.Keyword => "關鍵字",
        CompletionKind.Variable => "變數",
        CompletionKind.AddressSpace => "位址",
        CompletionKind.Type => "型別",
        CompletionKind.ErrorKind => "錯誤類別",
        CompletionKind.Option => "選項",
        CompletionKind.Constant => "常數",
        _ => "",
    };

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, Text);
}

/// <summary>
/// 補全清單視窗。只用 Tab 確認：Enter 先關掉清單，再照常交給編輯器換行（D-045）。
/// 顏色取自主題資源（D-040），深色模式下不會是系統的淺色。
/// </summary>
internal sealed class ScriptCompletionWindow : CompletionWindow
{
    public ScriptCompletionWindow(TextArea textArea) : base(textArea)
    {
        Width = ScriptCompletionData.ItemWidth + 60;   // 項目寬度 + AvalonEdit 的圖示欄、邊距與捲軸
        CloseWhenCaretAtBeginning = true;
        CompletionList.IsFiltering = false;   // 篩選與排序由 ScriptCompletion 負責
        SetResourceReference(BackgroundProperty, "PanelBack");
        SetResourceReference(BorderBrushProperty, "PanelBorder");
        SetResourceReference(ForegroundProperty, "Text");
        // 不套用 PlainList：它設定的 VirtualizationMode 在清單量測後不能再變（主題資源晚到時會丟例外）
        var list = CompletionList.ListBox;
        list.Background = Brushes.Transparent;
        list.BorderThickness = new Thickness(0);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SetResourceReference(ForegroundProperty, "Text");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PlainItem");
    }

    public IReadOnlyList<CompletionItem> Items =>
        CompletionList.CompletionData.OfType<ScriptCompletionData>().Select(d => d.Item).ToList();

    public CompletionItem? SelectedItem => (CompletionList.SelectedItem as ScriptCompletionData)?.Item;

    /// <summary>換上新的候選（依 ScriptCompletion 的順序）並選第一個。</summary>
    public void SetItems(IReadOnlyList<CompletionItem> items)
    {
        var data = CompletionList.CompletionData;
        data.Clear();
        foreach (var i in items) data.Add(new ScriptCompletionData(i));
        if (data.Count > 0)
        {
            CompletionList.ListBox.SelectedIndex = 0;
            CompletionList.ListBox.ScrollIntoView(CompletionList.ListBox.SelectedItem);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Close();          // 不標成 Handled：編輯器照常換行
            return;
        }
        base.OnKeyDown(e);
    }
}
