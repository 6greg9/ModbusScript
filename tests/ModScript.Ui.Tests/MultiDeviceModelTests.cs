using ModScript.Runtime;
using ModScript.Runtime.Logging;
using ModScript.Ui.Core.Models;
using ModScript.Ui.Core.Services;
using static ModScript.Ui.Tests.Events;

namespace ModScript.Ui.Tests;

/// <summary>多台裝置（D-049）在封包面板、log 檔與模擬裝置的呈現。</summary>
public class MultiDeviceModelTests
{
    [Fact]
    public void PacketLog_ShowsDeviceName_OnlyForNamedDevices()
    {
        var log = new PacketLog { LineText = l => $"line{l}" };
        log.Apply(Started());
        log.Apply(Enter(3));
        log.Apply(Tx(3, 1, 1) with { Device = "meter" });
        log.Apply(Rx(3, 2, 2) with { Device = "meter" });
        log.Apply(Tx(3, 3, 3));
        log.Apply(Rx(3, 4, 4));
        var t = log.Groups.Single().Transactions;
        Assert.Equal((true, "meter"), (t[0].HasDevice, t[0].DeviceText));
        Assert.Equal(new byte[] { 2 }, t[0].Rx);
        Assert.Equal((false, ""), (t[1].HasDevice, t[1].DeviceText));
    }

    [Fact]
    public void PacketLog_RxWithoutTx_KeepsDevice()
    {
        var log = new PacketLog();
        log.Apply(Started());
        log.Apply(Rx(5, 1, 9) with { Device = "plc" });
        Assert.Equal("plc", log.Groups.Single().Transactions.Single().Device);
    }

    [Fact]
    public void RunLog_TraceLines_TagNamedDevices()
    {
        var f = new RunLogFormatter("t", simulated: true, trace: true);
        f.Format(Started());
        var tx = Assert.Single(f.Format(Tx(2, 1, 0x01, 0x02) with { Device = "plc" }));
        Assert.Contains("TX [plc] 01 02", tx);
        var plain = Assert.Single(f.Format(Tx(2, 1, 0x01)));
        Assert.Contains("TX 01", plain);
    }

    [Fact]
    public async Task ScriptRunService_Simulated_MultiDevice()
    {
        var provider = new TransportProvider(() => new Runtime.Transport.SimulatedNetwork());
        using var svc = new ScriptRunService(provider);
        svc.Start(new RunRequest("""
            connect tcp "10.0.0.1" as plc
            connect rtu "COM3" unit 3 as meter
            plc.hr[0] = 5
            meter.hr[0] = 6
            """, Transport: TransportMode.Simulated));
        var result = await svc.Completion!;
        Assert.Equal(FinishStatus.Completed, result.Status);
        Assert.Equal(5, provider.Simulation!.MemoryOf("plc")!.HoldingRegisters[0]);
        Assert.Equal(6, provider.Simulation.MemoryOf("meter")!.HoldingRegisters[0]);
    }
}
