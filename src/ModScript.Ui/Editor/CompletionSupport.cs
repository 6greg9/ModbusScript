using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using ModScript.Language.Completion;

namespace ModScript.Ui.Editor;

/// <summary>AvalonEdit 的一個候選：顯示文字與種類標籤，說明顯示在 ToolTip（D-045）。</summary>
internal sealed class ScriptCompletionData(CompletionItem item) : ICompletionData
{
    public const double ItemWidth = 280;
    private object? _content;

    public CompletionItem Item { get; } = item;
    public string Text => Item.Text;
    public IImage? Image => null;
    public double Priority => 0;
    public object Description => Item.Description;

    public object Content => _content ??= BuildContent();

    private Control BuildContent()
    {
        // AvalonEdit 把內容放在水平 StackPanel 裡，不會撐滿：用固定寬度讓種類標籤靠右
        var grid = new Grid { Width = ItemWidth, Margin = new Thickness(6, 2, 6, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock { Text = Item.Text, VerticalAlignment = VerticalAlignment.Center };
        name[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("MonoFont");
        name[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Text");

        var kind = new TextBlock
        {
            Text = KindLabel(Item.Kind), FontSize = 11, Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        kind[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MutedText");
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
        CompletionKind.Device => "裝置",
        CompletionKind.Subroutine => "副程式",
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
        CompletionList.CompletionAcceptKeys = [Key.Tab];
    }

    public IReadOnlyList<CompletionItem> Items =>
        CompletionList.CompletionData.OfType<ScriptCompletionData>().Select(d => d.Item).ToList();

    /// <summary>換上新的候選（依 ScriptCompletion 的順序）並選第一個。</summary>
    public void SetItems(IReadOnlyList<CompletionItem> items)
    {
        var rows = items.Select(i => new ScriptCompletionData(i)).ToArray();
        var data = CompletionList.CompletionData;
        data.Clear();
        foreach (var row in rows) data.Add(row);

        var list = CompletionList.ListBox;
        if (!list.Classes.Contains("plainList"))
        {
            list.Classes.Add("plainList");
            list[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("PanelBack");
            list[!TemplatedControl.BorderBrushProperty] = new DynamicResourceExtension("PanelBorder");
            list[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension("Text");
            list.BorderThickness = new Thickness(1);
        }
        list.ItemsSource = rows;
        list.SelectedIndex = 0;
        list.ScrollIntoView(0);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Hide();          // 不標成 Handled：編輯器照常換行
            return;
        }
        base.OnKeyDown(e);
    }
}
