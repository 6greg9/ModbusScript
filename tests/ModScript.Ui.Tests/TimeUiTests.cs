using System.Reactive.Linq;
using ModScript.Runtime;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using static ModScript.Ui.Tests.Events;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

/// <summary>`wait … for`（D-052）在 GUI 的行狀態與封包面板。</summary>
public class TimeUiTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static LineWaiting Held(int line, int poll, int heldMs, int forMs) =>
        Wait(line, poll, "1") with { Held = TimeSpan.FromMilliseconds(heldMs), HoldFor = TimeSpan.FromMilliseconds(forMs) };

    [Fact]
    public void Tracker_WaitInfo_HasHeldText()
    {
        var t = new LineStateTracker();
        t.Reset(null);
        t.Apply(Enter(2));
        t.Apply(Held(2, 3, 6150, 10_000));
        Assert.Equal(new WaitInfo(3, "1", "已成立 6.1s / 10s"), t.WaitOf(2));

        t.Apply(Wait(4, 1, "0"));                     // 沒有 for
        Assert.Null(t.WaitOf(4)!.Value.Held);
    }

    [Fact]
    public void PacketLog_WaitSummary_HasHeldText()
    {
        var log = new PacketLog();
        log.Apply(Started());
        log.Apply(Tx(2, 1, 0x01));
        log.Apply(Held(2, 2, 250, 1000));
        var g = log.Groups.Single();
        Assert.Equal("×2，最後值 1，已成立 250ms / 1s", g.Summary);

        log.Apply(Tx(3, 2, 0x01));
        log.Apply(Wait(3, 1, "0"));
        Assert.Equal("×1，最後值 0", log.Groups[1].Summary);
    }

    [Fact]
    public Task WaitFor_InRunningScript_ShowsHeld() => OnDispatcher(async s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        vm.Editor.Load(C + "hr[0] = 1\nwait hr[0] == 1 for 2s every 50ms timeout 10s\n");
        await vm.RunCommand.Execute();
        await WaitUntil(() => vm.Editor.Tracker.WaitOf(3) is { Held: { } h } && h.Contains("/ 2s"));
        Assert.StartsWith("已成立 ", vm.Editor.Tracker.WaitOf(3)!.Value.Held);
        await WaitUntil(() => vm.Packets.Groups.Any(g => g.Summary.Contains("/ 2s")));
        await vm.StopCommand.Execute();
        await WaitUntil(() => vm.RunState == RunState.Idle);
    });
}
