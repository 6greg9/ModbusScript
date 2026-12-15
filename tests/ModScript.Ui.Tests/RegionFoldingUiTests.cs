using Avalonia.Threading;
using AvaloniaEdit.Folding;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;
using ModScript.Ui.Views;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>編輯器的 #region 摺疊（D-057）。</summary>
public class RegionFoldingUiTests
{
    private const string Script =
        "connect tcp \"127.0.0.1\"\n" +   // 1
        "#region 初始化\n" +               // 2
        "hr[0] = 1\n" +                    // 3
        "hr[1] = 2\n" +                    // 4
        "#endregion\n" +                   // 5
        "// #region 檢查\n" +              // 6
        "log \"a\"\n" +                    // 7
        "// #endregion\n" +                // 8
        "log \"done\"\n";                  // 9

    private static async Task<(MainViewModel Vm, MainWindow Window, ScriptEditor Editor)> Open(ModScript.Ui.Infrastructure.AppSchedulers s, string text)
    {
        var vm = VmFixture.Create(s).Vm;
        vm.Editor.Load(text);
        var window = new MainWindow(vm) { ShowInTaskbar = false, Width = 1000, Height = 700 };
        window.Show();
        var editor = await Find<ScriptEditor>(window, "ScriptEditor");
        await WaitUntil(() => editor.Folding is not null && editor.Editor.TextArea.TextView.VisualLinesValid);
        return (vm, window, editor);
    }

    private static List<FoldingSection> Folds(ScriptEditor editor) => editor.Folding!.Manager.AllFoldings.ToList();

    private static async Task Settle() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    /// <summary>畫面上看得到的程式行（每一個畫面行的第一行）。</summary>
    private static async Task<List<int>> VisibleLines(ScriptEditor editor)
    {
        var tv = editor.Editor.TextArea.TextView;
        tv.InvalidateVisual();
        await WaitUntil(() => tv.VisualLinesValid);
        return tv.VisualLines.Select(v => v.FirstDocumentLine.LineNumber).ToList();
    }

    [Fact]
    public Task Regions_Fold_AndRevealExpands() => OnDispatcher(async s =>
    {
        var (vm, window, editor) = await Open(s, Script);
        using var _ = vm;
        try
        {
            var folds = Folds(editor);
            Assert.Equal(["初始化", "檢查"], folds.Select(f => f.Title));
            Assert.All(folds, f => Assert.False(f.IsFolded));          // 開檔時全部展開

            folds[0].IsFolded = true;
            var visible = await VisibleLines(editor);
            Assert.Contains(2, visible);                                  // #region 那一行留著
            Assert.DoesNotContain(3, visible);
            Assert.DoesNotContain(5, visible);
            Assert.Contains(6, visible);

            vm.Editor.Reveal(4);                                          // 問題面板、輸出跳到藏起來的行
            Assert.False(folds[0].IsFolded);
            Assert.Contains(4, await VisibleLines(editor));

            folds[0].IsFolded = true;
            vm.Editor.Reveal(2);                                          // #region 那一行本身看得到：不用展開
            Assert.True(folds[0].IsFolded);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Editing_UpdatesRegions_FormatKeepsFolded_LoadResets() => OnDispatcher(async s =>
    {
        var (vm, window, editor) = await Open(s, Script);
        using var _ = vm;
        try
        {
            var doc = vm.Editor.Document;
            doc.Insert(doc.TextLength, "#region 結尾\nlog \"x\"\n#endregion\n");
            await Settle();
            Assert.Equal(["初始化", "檢查", "結尾"], Folds(editor).Select(f => f.Title));

            // 格式化會換掉整份文字：摺疊狀態依順序保留
            doc.Replace(doc.GetLineByNumber(3).Offset, 0, "      ");    // 縮排亂掉，讓格式化真的改文字
            await Settle();
            Folds(editor)[1].IsFolded = true;
            var result = vm.Editor.Format();
            Assert.True(result.Succeeded);
            Assert.NotEqual(-1, doc.Text.IndexOf("\nhr[0] = 1\n", StringComparison.Ordinal));
            await Settle();
            Assert.Equal([false, true, false], Folds(editor).Select(f => f.IsFolded));

            doc.UndoStack.Undo();                                          // 復原格式化也一樣
            await Settle();
            Assert.Equal([false, true, false], Folds(editor).Select(f => f.IsFolded));

            vm.Editor.Load(Script);                                        // 開檔：全部展開
            await Settle();
            Assert.Equal([false, false], Folds(editor).Select(f => f.IsFolded));

            doc.Remove(doc.GetLineByNumber(5).Offset, doc.GetLineByNumber(5).TotalLength);   // 拿掉 #endregion：沒有配對就不摺
            await Settle();
            Assert.Equal(["檢查"], Folds(editor).Select(f => f.Title));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task HiddenLines_PauseExpands_RunningAndErrorsShowOnFoldedLine() => OnDispatcher(async s =>
    {
        var (vm, window, editor) = await Open(s, Script);
        using var _ = vm;
        try
        {
            var folds = Folds(editor);
            folds[0].IsFolded = true;
            folds[1].IsFolded = true;
            var tv = editor.Editor.TextArea.TextView;
            await VisibleLines(editor);

            // 執行中的行藏在摺疊裡（沒有跟隨執行）：狀態畫在摺起來的那一行
            vm.Editor.FollowExecution = false;
            vm.ApplyBatch([Events.Enter(3)]);
            var folded = tv.VisualLines.Single(v => v.FirstDocumentLine.LineNumber == 2);
            Assert.Equal(3, LineStateRenderer.VisibleLine(folded, vm.Editor.Tracker));
            Assert.True(folds[0].IsFolded);

            // 停在藏起來的行：展開
            vm.ApplyBatch([new Paused(At(0), L(4), PauseReason.Breakpoint)]);
            await Settle();
            Assert.False(folds[0].IsFolded);
            Assert.True(folds[1].IsFolded);

            // 錯誤藏在摺疊裡：波浪底線畫在區段名稱底下
            vm.Editor.Diagnostics = [new Diagnostic(Severity.Error, "MS1101", "x", new SourceSpan(7, 1, 7, 4))];
            await VisibleLines(editor);
            await WaitUntil(() => editor.DiagnosticLayer!.FoldSquiggles == 1);
            folds[1].IsFolded = false;
            await VisibleLines(editor);
            await WaitUntil(() => editor.DiagnosticLayer!.FoldSquiggles == 0);
        }
        finally { window.Close(); }
    });
}
