using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>多台裝置（D-049）與 continue（D-050）的執行期語意。</summary>
public class MultiDeviceTests
{
    private sealed record SimOutcome(ScriptResult Result, List<ExecEvent> Events, SimulatedNetwork Net)
    {
        public IEnumerable<string> Logs => Events.OfType<LogEmitted>().Select(l => l.Message);
    }

    private static async Task<SimOutcome> RunSim(string src, SimulatedNetwork? net = null, bool analyze = true)
    {
        net ??= new SimulatedNetwork();
        var interp = new Interpreter(analyze ? Compile(src) : ParseOnly(src), net);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return new SimOutcome(result, interp.Events.Drain(), net);
    }

    /// <summary>每次 Create 建立新的 FakeTransport（依序記錄），可在建立時調整。</summary>
    private sealed class RecordingFactory(Action<int, FakeTransport>? setup = null) : ITransportFactory
    {
        public List<(ConnectOptions Options, FakeTransport Transport)> Created { get; } = new();

        public IModbusTransport Create(ConnectOptions options)
        {
            var t = new FakeTransport();
            setup?.Invoke(Created.Count, t);
            Created.Add((options, t));
            return t;
        }
    }

    // ───────────── 裝置與連線 ─────────────

    [Fact]
    public async Task TwoTcpDevices_SeparateConnectionsAndMemory()
    {
        var o = await RunSim("""
            connect tcp "10.0.0.1" as plc
            connect tcp "10.0.0.2:1502" as meter
            plc.hr[0] = 11
            meter.hr[0] = 22
            log "{plc.hr[0]} {meter.hr[0]}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "11 22" }, o.Logs);
        Assert.Equal(2, o.Net.Transports.Count);
        Assert.Equal(11, o.Net.MemoryOf("plc")!.HoldingRegisters[0]);
        Assert.Equal(22, o.Net.MemoryOf("meter")!.HoldingRegisters[0]);
        Assert.Equal(new[] { "plc", "meter", "plc", "meter" }, o.Events.OfType<FrameSent>().Select(f => f.Device));
        Assert.Equal(new[] { "plc", "meter", "plc", "meter" }, o.Events.OfType<FrameReceived>().Select(f => f.Device));
        Assert.All(o.Net.Transports, t => Assert.True(t.IsDisposed));   // 結束時全部關閉
    }

    [Fact]
    public async Task SharedRtuPort_OneTransport_UnitsSeparate()
    {
        var o = await RunSim("""
            connect rtu "COM3" baud 19200 unit 3 as meter
            connect rtu "com3" baud 19200 unit 5 as inverter
            meter.hr[0] = 1
            inverter.hr[0] = 2
            log "{meter.hr[0]} {inverter.hr[0]}"
            """);
        Assert.Equal(new[] { "1 2" }, o.Logs);
        var t = Assert.Single(o.Net.Transports);                 // 一個序列埠只開一次
        Assert.Equal(1, t.ConnectCount);
        Assert.Equal(new byte[] { 3, 5, 3, 5 }, t.Calls.Select(c => c.Unit));
    }

    [Fact]
    public async Task UnitStatement_OnlyAffectsDefaultDevice()
    {
        var o = await RunSim("""
            connect tcp "h" unit 1
            connect tcp "H:502" unit 9 as other
            unit 2
            hr[0] = 1
            other.hr[0] = 2
            """);
        var t = Assert.Single(o.Net.Transports);                 // 端點相同：預設裝置與 other 共用
        Assert.Equal(new byte[] { 2, 9 }, t.Calls.Select(c => c.Unit));
        Assert.Equal(new string?[] { null, "other" }, o.Events.OfType<FrameSent>().Select(f => f.Device));
    }

    [Fact]
    public async Task ReadCache_IsPerDevice()
    {
        var o = await RunSim("""
            connect tcp "a" as x
            connect tcp "b" as y
            let s = x.hr[0] + y.hr[0] + x.hr[0]
            log "{s}"
            """);
        Assert.Equal(2, o.Events.OfType<FrameSent>().Count());
    }

    [Fact]
    public async Task Reconnect_SameName_OpensNewLink_AndClosesUnusedOne()
    {
        var f = new RecordingFactory();
        var interp = new Interpreter(Compile("""
            connect tcp "a" as x
            connect tcp "a" as y
            connect tcp "b" as x
            y.hr[0] = 1
            x.hr[0] = 2
            connect tcp "c" as y
            x.hr[1] = 3
            """), f);
        var r = await interp.RunAsync();
        Assert.Equal(FinishStatus.Completed, r.Status);
        Assert.Equal(new[] { "a", "b", "c" }, f.Created.Select(c => c.Options.Target));
        Assert.Equal(new byte[] { 1 }, f.Created[0].Transport.Calls.Select(c => c.Unit));   // y 仍在 a 上，所以 a 沒有被關掉
        Assert.Equal(2, f.Created[1].Transport.Calls.Count);
        Assert.All(f.Created, c => Assert.True(c.Transport.IsDisposed));
    }

    [Fact]
    public async Task ConnectAgain_ClosesOldLink_WhenNoOtherDevice()
    {
        var f = new RecordingFactory();
        var interp = new Interpreter(Compile("connect tcp \"a\" as x\nconnect tcp \"a\" as x\nx.hr[0] = 1"), f);
        await interp.RunAsync();
        Assert.Equal(2, f.Created.Count);                         // 同一個名稱再 connect 一次一定會重連
        Assert.Empty(f.Created[0].Transport.Calls);
        Assert.Single(f.Created[1].Transport.Calls);
    }

    [Fact]
    public async Task SharedLink_Disconnect_AffectsAllDevices_ReconnectRestoresOnlyThatName()
    {
        var f = new RecordingFactory((i, t) => t.SimulateDisconnect = i == 0);
        var interp = new Interpreter(Compile("""
            connect rtu "COM3" unit 1 as a
            connect rtu "COM3" unit 2 as b
            try {
                a.hr[0] = 1
            } catch comm {
                log "1 {error_code} {error_device}"
            }
            try {
                b.hr[0] = 1
            } catch comm {
                log "2 {error_code} {error_device} {error_message}"
            }
            connect rtu "COM3" unit 1 as a
            a.hr[0] = 1
            try {
                b.hr[0] = 1
            } catch comm {
                log "3 {error_code}"
            }
            """), f);
        var r = await interp.RunAsync();
        Assert.Equal(FinishStatus.Completed, r.Status);
        var logs = interp.Events.Drain().OfType<LogEmitted>().Select(l => l.Message).ToList();
        Assert.Equal(new[]
        {
            "1 MS3103 a",
            "2 MS3104 b 裝置 b 尚未連線（請先執行 connect … as b）",
            "3 MS3104",
        }, logs);
        Assert.Equal(2, f.Created.Count);
        Assert.Single(f.Created[1].Transport.Calls);              // 重連後只有 a 用新的連線
    }

    [Fact]
    public async Task ErrorMessages_NameTheDevice()
    {
        var fake = new FakeTransport { SimulateTimeout = true };
        var o = await Run("connect tcp \"h\" as meter\nmeter.hr[0] = 1", fake);
        Assert.Equal(RuntimeCodes.ModbusTimeout, o.Result.Error!.Code);
        Assert.Equal("Modbus 逾時（裝置 meter）：FC06 沒有回應", o.Result.Error.Message);

        var d = await Run("connect tcp \"h\"\nhr[0] = 1", new FakeTransport { SimulateTimeout = true });
        Assert.Equal("Modbus 逾時：FC06 沒有回應", d.Result.Error!.Message);   // 預設裝置的訊息不變

        var nc = await Run("connect tcp \"h\"\nm.hr[0] = 1", analyze: false);
        Assert.Equal((RuntimeCodes.NotConnected, "裝置 m 尚未連線（請先執行 connect … as m）"), (nc.Result.Error!.Code, nc.Result.Error.Message));
    }

    [Fact]
    public async Task ErrorDevice_EmptyForDefaultAndNonDeviceErrors()
    {
        var o = await Run(Connect + """
            try {
                expect hr[0] == 1
            } catch {
                log "[{error_device}]"
            }
            """);
        Assert.Equal(new[] { "[]" }, o.Logs);
    }

    [Fact]
    public async Task FailedConnect_LeavesDeviceDisconnected()
    {
        var f = new RecordingFactory((i, t) => t.ConnectFailure = i == 1 ? new IOException("拒絕") : null);
        var interp = new Interpreter(Compile("""
            connect tcp "a" as x
            try {
                connect tcp "b" as x
            } catch comm {
                log "{error_device} {error_code}"
            }
            try {
                x.hr[0] = 1
            } catch comm {
                log "{error_code}"
            }
            """), f);
        await interp.RunAsync();
        Assert.Equal(new[] { "x MS3103", "MS3104" }, interp.Events.Drain().OfType<LogEmitted>().Select(l => l.Message));
        Assert.True(f.Created[0].Transport.IsDisposed);           // 原本的連線在重新 connect 時就解除了
    }

    [Fact]
    public async Task MS3207_SharedEndpoint_SettingsMismatch_AtRuntime()
    {
        var o = await RunSim("""
            let n = 3
            connect rtu "COM{n}" baud 9600 as a
            try {
                connect rtu "COM3" baud 19200 as b
            } catch script {
                log "{error_code} {error_device}"
            }
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "MS3207 b" }, o.Logs);
        Assert.Equal(ErrorKind.Script, RuntimeCodes.KindOf(RuntimeCodes.LinkSettingsMismatch));
    }

    // ───────────── 模擬裝置（SimulatedNetwork） ─────────────

    [Fact]
    public async Task Simulation_PresetsAppliedOnFirstConnect_MemoryPerUnit()
    {
        var net = new SimulatedNetwork();
        net.AddPreset(null, m => m.HoldingRegisters[0] = 7);
        net.AddPreset("plc", m => m.HoldingRegisters[0] = 5);
        net.AddPreset("ghost", m => m.HoldingRegisters[0] = 1);
        var o = await RunSim("""
            connect tcp "h" unit 2
            connect tcp "p" as plc
            log "{hr[0]} {plc.hr[0]}"
            plc.hr[0] = 6
            connect tcp "p" as plc
            log "{plc.hr[0]}"
            unit 3
            log "{hr[0]}"
            unit 2
            log "{hr[0]}"
            """, net);
        Assert.Equal(new[] { "7 5", "6", "0", "7" }, o.Logs);
        Assert.Equal(new string?[] { "ghost" }, net.UnappliedPresetDevices);
    }

    // ───────────── NModbus ─────────────

    [Fact]
    public async Task NModbus_TwoEndpoints_AndTwoUnitsOnOneConnection()
    {
        await using var s1 = new TcpSlave(1);
        var unit2 = new NModbus.Data.DefaultSlaveDataStore();
        s1.AddUnit(2, unit2);
        await using var s2 = new TcpSlave(1);
        var src = """
            connect tcp "127.0.0.1:P1" unit 1 timeout 1s as a
            connect tcp "127.0.0.1:P1" unit 2 timeout 1s as b
            connect tcp "127.0.0.1:P2" timeout 1s as c
            a.hr[0] = 11
            b.hr[0] = 22
            c.hr[0] = a.hr[0] + b.hr[0]
            """.Replace("P1", s1.Port.ToString()).Replace("P2", s2.Port.ToString());
        var interp = new Interpreter(Compile(src), new NModbusTransportFactory());
        var r = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(r.Status == FinishStatus.Completed, r.Error?.ToString());
        Assert.Equal(11, s1.Store.HoldingRegisters.ReadPoints(0, 1)[0]);
        Assert.Equal(22, unit2.HoldingRegisters.ReadPoints(0, 1)[0]);
        Assert.Equal(33, s2.Store.HoldingRegisters.ReadPoints(0, 1)[0]);
    }

    // ───────────── continue（D-050） ─────────────

    [Fact]
    public async Task Continue_InRepeat_SkipsRestOfIteration()
    {
        var o = await Run(Connect + """
            repeat 5 as i {
                hr[i] = i
                if i % 2 == 0 {
                    continue
                }
                log "{i}"
            }
            log "end"
            """);
        Assert.Equal(new[] { "1", "3", "end" }, o.Logs);
        Assert.Equal(new ushort[] { 0, 1, 2, 3, 4 }, o.Fake.HoldingRegisters[..5]);
    }

    [Fact]
    public async Task Continue_InWhile_ReevaluatesCondition()
    {
        var o = await Run(Connect + """
            let n = 0
            while n < 5 {
                let n = n + 1
                hr[0] = n
                if n == 2 {
                    continue
                }
                log "{n}"
            }
            """);
        Assert.Equal(new[] { "1", "3", "4", "5" }, o.Logs);
    }

    [Fact]
    public async Task Continue_InLoop_WithBreak()
    {
        var o = await Run(Connect + """
            let n = 0
            loop {
                let n = n + 1
                hr[0] = n
                if n < 3 {
                    continue
                }
                log "{n}"
                break
            }
            """);
        Assert.Equal(new[] { "3" }, o.Logs);
    }

    [Fact]
    public async Task Continue_ThroughTryAndCatch()
    {
        var o = await Run(Connect + """
            repeat 3 as i {
                hr[0] = i
                try {
                    if i == 1 {
                        continue
                    }
                    if i == 2 {
                        fail "x"
                    }
                    log "try {i}"
                } catch fail {
                    log "catch {i}"
                    continue
                }
                log "after {i}"
            }
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "try 0", "after 0", "catch 2" }, o.Logs);
        Assert.Single(o.Events.OfType<ErrorCaught>());            // try 內的 continue 不是錯誤
    }

    [Fact]
    public async Task Continue_InnermostLoopOnly()
    {
        var o = await Run(Connect + """
            repeat 2 as i {
                repeat 3 as j {
                    hr[0] = j
                    if j == 1 {
                        continue
                    }
                    log "{i}{j}"
                }
            }
            """);
        Assert.Equal(new[] { "00", "02", "10", "12" }, o.Logs);
    }
}
