using Avalonia.Controls;
using Avalonia.Threading;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Views;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>編輯器標題列的「跟隨執行」與「已執行」：選擇記在 settings.json。</summary>
public class FollowExecutionUiTests
{
    [Fact]
    public Task ShowDoneLines_LoadsPersistsAndRedraws() => OnDispatcher(s =>
    {
        var settings = new FakeSettings(new AppSettings { ShowDoneLines = false });
        using var vm = VmFixture.Create(s, settings: settings).Vm;
        Assert.False(vm.Editor.ShowDoneLines);
        Assert.Equal(0, settings.UpdateCount);

        int redraws = 0;
        vm.Editor.VisualsChanged += (_, _) => redraws++;
        vm.Editor.ShowDoneLines = true;
        Assert.True(settings.Current.ShowDoneLines);
        Assert.Equal(1, redraws);                              // 切換後立即重畫，不用等下一個事件
        Assert.True(settings.Current.FollowExecution);         // 不影響另一個設定
        return Task.CompletedTask;
    });

    [Fact]
    public void ShowDoneLines_DefaultsToOn() => Assert.True(new AppSettings().ShowDoneLines);

    [Fact]
    public Task ShowDoneLinesCheck_BindsToEditor() => OnDispatcher(async s =>
    {
        using var vm = VmFixture.Create(s).Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var check = window.FindControl<CheckBox>("ShowDoneLinesCheck")!;
            Assert.True(check.IsVisible);
            Assert.True(check.IsChecked);
            check.IsChecked = false;
            Assert.False(vm.Editor.ShowDoneLines);
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });

    [Fact]
    public Task Setting_LoadsAndPersists() => OnDispatcher(s =>
    {
        var settings = new FakeSettings(new AppSettings { FollowExecution = false });
        using var vm = VmFixture.Create(s, settings: settings).Vm;
        Assert.False(vm.Editor.FollowExecution);
        Assert.Equal(0, settings.UpdateCount);                 // 讀入設定時不回寫

        vm.Editor.FollowExecution = true;
        Assert.True(settings.Current.FollowExecution);
        vm.Editor.FollowExecution = false;
        Assert.False(settings.Current.FollowExecution);
        return Task.CompletedTask;
    });

    [Fact]
    public void Setting_DefaultsToOn() => Assert.True(new AppSettings().FollowExecution);

    [Fact]
    public Task Off_HighlightMovesButNoReveal() => OnDispatcher(s =>
    {
        using var vm = VmFixture.Create(s, settings: new FakeSettings(new AppSettings { FollowExecution = false })).Vm;
        var revealed = new List<int>();
        vm.Editor.RevealRequested += (_, line) => revealed.Add(line);

        vm.ApplyBatch([Events.Enter(5)]);
        Assert.Equal(5, vm.Editor.Tracker.CurrentLine);        // 行高亮照常移動
        Assert.Empty(revealed);                                // 但不捲動

        vm.Editor.FollowExecution = true;
        Assert.Equal([5], revealed);                           // 打開時立即捲到目前的行
        vm.ApplyBatch([Events.Enter(7)]);
        Assert.Equal([5, 7], revealed);

        vm.Editor.FollowExecution = false;                     // 關掉不捲動
        Assert.Equal([5, 7], revealed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TurningOn_WhenNotRunning_DoesNotScroll() => OnDispatcher(s =>
    {
        using var vm = VmFixture.Create(s, settings: new FakeSettings(new AppSettings { FollowExecution = false })).Vm;
        var revealed = new List<int>();
        vm.Editor.RevealRequested += (_, line) => revealed.Add(line);
        vm.Editor.FollowExecution = true;
        Assert.Empty(revealed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task CheckBox_InEditorHeader_BindsToSetting() => OnDispatcher(async s =>
    {
        using var vm = VmFixture.Create(s).Vm;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var check = window.FindControl<CheckBox>("FollowExecutionCheck")!;
            Assert.True(check.IsVisible);
            Assert.True(check.IsChecked);
            check.IsChecked = false;
            Assert.False(vm.Editor.FollowExecution);
        }
        finally
        {
            window.Close();
            await WaitUntil(() => !window.IsVisible);
        }
    });
}
