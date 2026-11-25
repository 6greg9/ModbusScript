using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModScript.Language;
using ModScript.Runtime;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Editor;
using ModScript.Ui.ViewModels;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>
/// 實際把編輯器畫成點陣圖取像素，確認行狀態的背景會跟著資料重畫
/// （ViewModel 測試只驗證資料，驗證不到畫面是否殘留）。
/// </summary>
public class EditorRenderTests
{
    private static async Task Pump()
    {
        for (int i = 0; i < 3; i++)
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>取第 line 行、x = 260 的像素顏色。</summary>
    private static Color PixelAt(ScriptEditor editor, int line)
    {
        var tv = editor.Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        var y = tv.GetVisualTopByDocumentLine(line) - tv.VerticalOffset + tv.DefaultLineHeight / 2;
        var p = tv.TranslatePoint(new Point(260, y), editor);
        var w = (int)editor.ActualWidth;
        var h = (int)editor.ActualHeight;
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(editor);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), px, 4, 0);
        return Color.FromArgb(px[3], px[2], px[1], px[0]);
    }

    private static (Window window, ScriptEditor editor, EditorViewModel vm) Show(AppSchedulersHolder s)
    {
        var vm = new EditorViewModel(new ScriptCheckService(), s.Value);
        vm.Load("connect tcp \"h\"\nhr[0] = 1\nhr[1] = 2\n");
        var editor = new ScriptEditor { ViewModel = vm };
        var window = new Window
        {
            Content = editor, Width = 600, Height = 300,
            Left = -20000, Top = -20000, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        window.Show();
        return (window, editor, vm);
    }

    private sealed record AppSchedulersHolder(Infrastructure.AppSchedulers Value);

    private static void MarkDone(EditorViewModel vm, int line)
    {
        vm.Tracker.Reset(ScriptParser.Parse(vm.Document.Text).Script);
        vm.Tracker.Apply(new LineEntered(T0, L(line), []));
        vm.Tracker.Apply(new LineExited(T0, L(line), LineResult.Ok));
        vm.NotifyVisualsChanged();
    }

    private static readonly Color Done = ((SolidColorBrush)EditorPalette.Light.Done).Color;

    [Fact]
    public void LineState_IsDrawn_AndCleared() => OnDispatcher(async s =>
    {
        var (window, editor, vm) = Show(new AppSchedulersHolder(s));
        try
        {
            await Pump();
            Assert.Equal(Colors.White, PixelAt(editor, 2));

            MarkDone(vm, 2);
            await Pump();
            Assert.Equal(Done, PixelAt(editor, 2));             // 綠色畫上去

            vm.Tracker.Reset(null);
            vm.NotifyVisualsChanged();
            await Pump();
            Assert.Equal(Colors.White, PixelAt(editor, 2));    // 清掉後畫面也要清掉
        }
        finally { window.Close(); }
    });

    [Fact]
    public void EditingAfterRun_ClearsGreenOnScreen() => OnDispatcher(async s =>
    {
        var (window, editor, vm) = Show(new AppSchedulersHolder(s));
        try
        {
            MarkDone(vm, 2);
            MarkDoneAlso(vm, 3);
            await Pump();
            Assert.Equal(Done, PixelAt(editor, 3));

            vm.Document.Insert(vm.Document.GetLineByNumber(2).Offset, "// 新的一行\n");   // 在第 2 行前插入
            await Pump();
            Assert.Equal(Colors.White, PixelAt(editor, 2));
            Assert.Equal(Colors.White, PixelAt(editor, 3));
            Assert.Equal(Colors.White, PixelAt(editor, 4));    // 原本的第 3 行移到第 4 行，也不能留綠色
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Finished_RemovesGreen_KeepsRed_OnScreen() => OnDispatcher(async s =>
    {
        var (window, editor, vm) = Show(new AppSchedulersHolder(s));
        try
        {
            MarkDone(vm, 2);
            vm.Tracker.Apply(new LineEntered(T0, L(3), []));
            vm.Tracker.Apply(new LineExited(T0, L(3), LineResult.Failed));
            vm.NotifyVisualsChanged();
            await Pump();
            Assert.Equal(Done, PixelAt(editor, 2));

            vm.Tracker.Apply(new ScriptFinished(T0, FinishStatus.Failed, null, null));
            vm.NotifyVisualsChanged();
            await Pump();
            Assert.Equal(Colors.White, PixelAt(editor, 2));                                  // 綠色消失
            Assert.Equal(((SolidColorBrush)EditorPalette.Light.Failed).Color, PixelAt(editor, 3));   // 紅色留著
        }
        finally { window.Close(); }
    });

    private static void MarkDoneAlso(EditorViewModel vm, int line)
    {
        vm.Tracker.Apply(new LineEntered(T0, L(line), []));
        vm.Tracker.Apply(new LineExited(T0, L(line), LineResult.Ok));
        vm.NotifyVisualsChanged();
    }
}
