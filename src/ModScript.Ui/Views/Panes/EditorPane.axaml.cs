using Avalonia;
using Avalonia.Controls;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Views.Panes;

/// <summary>
/// 編輯器面板。Dock 移動面板時會重新建立，所以掛上視覺樹時才接上 EditorViewModel、
/// 拿下時解開，並告訴主視窗目前是哪一個編輯器（F9、格式化、游標位置用）。
/// </summary>
public partial class EditorPane : UserControl
{
    public EditorPane() => InitializeComponent();

    public ScriptEditor Editor => ScriptEditor;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is MainViewModel vm) ScriptEditor.ViewModel = vm.Editor;
        (TopLevel.GetTopLevel(this) as MainWindow)?.AttachEditor(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (e.Root as MainWindow)?.DetachEditor(this);
        ScriptEditor.ViewModel = null;
        base.OnDetachedFromVisualTree(e);
    }
}
