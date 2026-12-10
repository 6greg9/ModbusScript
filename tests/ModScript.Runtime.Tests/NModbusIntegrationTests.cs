using System.Net;
using System.Net.Sockets;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using NModbus;
using NModbus.IO;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>in-process NModbus TCP slave。</summary>
internal sealed class TcpSlave : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly ModbusFactory _factory = new();
    private readonly IModbusSlaveNetwork _network;
    public ISlaveDataStore Store { get; }
    public int Port { get; }

    public TcpSlave(byte unit = 1, ISlaveDataStore? store = null)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _network = _factory.CreateSlaveNetwork(_listener);
        Store = store ?? new NModbus.Data.DefaultSlaveDataStore();
        _network.AddSlave(_factory.CreateSlave(unit, Store));
        _loop = Task.Run(() => _network.ListenAsync(_cts.Token));
    }

    /// <summary>同一個連線上的另一個 unit（多台裝置共用連線，D-049）。</summary>
    public void AddUnit(byte unit, ISlaveDataStore store) => _network.AddSlave(_factory.CreateSlave(unit, store));

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    }
}

public class NModbusIntegrationTests
{
    private static Interpreter CreateReal(string src, ExecutionControl? control = null) =>
        new(Compile(src), new NModbusTransportFactory(), control);

    [Fact]
    public async Task SpecExample_AgainstTcpSlave_StoppedInLoop()
    {
        await using var slave = new TcpSlave();
        var store = slave.Store;
        store.CoilInputs.WritePoints(5, [true]);                       // di[5] = ON
        store.InputRegisters.WritePoints(10, [0x0BB8, 0x0000]);         // ir[10]:i32，CDAB → 0x00000BB8 = 3000
        store.InputRegisters.WritePoints(20, [1000]);                   // ir[20] > 900 → break

        var src = File.ReadAllText(Path.Combine(ExamplesDir(), "spec_example.mbs"))
            .Replace("192.168.1.10:502", $"127.0.0.1:{slave.Port}");
        var control = new ExecutionControl();
        var interp = CreateReal(src, control);

        // 模擬裝置：script 寫入 hr[100] = 1234 後，把 bit 3 拉起來
        using var simCts = new CancellationTokenSource();
        var sim = Task.Run(async () =>
        {
            while (!simCts.IsCancellationRequested)
            {
                var v = store.HoldingRegisters.ReadPoints(100, 1)[0];
                if (v == 1234) { store.HoldingRegisters.WritePoints(100, [(ushort)(v | 8)]); return; }
                await Task.Delay(5);
            }
        });

        var run = interp.RunAsync();
        await WaitUntil(() => store.HoldingRegisters.ReadPoints(0, 1)[0] >= 2, 10_000);   // loop 至少跑了 2 次
        control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        simCts.Cancel();

        Assert.True(result.Status == FinishStatus.Stopped, result.Error?.ToString());
        Assert.Equal(FinallyStatus.Completed, result.Finally!.Status);

        // 裝置狀態
        Assert.False(store.CoilDiscretes.ReadPoints(0, 1)[0]);                              // finally: coil[0] = OFF
        Assert.Equal(new ushort[] { 0xF5C3, 0x4048 }, store.HoldingRegisters.ReadPoints(200, 2)); // f32 3.14，CDAB
        Assert.Equal(new ushort[] { 1, 2, 3, 4 }, store.HoldingRegisters.ReadPoints(300, 4));
        Assert.Equal(0, store.HoldingRegisters.ReadPoints(400, 1)[0]);                       // repeat 第一圈 i=0 即 break

        var events = interp.Events.Drain();
        Assert.Contains("speed = 3000", events.OfType<LogEmitted>().Select(l => l.Message));
        Assert.Contains("超過上限", events.OfType<LogEmitted>().Select(l => l.Message));

        // 封包 bytes：hr[100] = 1234 → FC06
        var line6 = events.OfType<FrameSent>().First(f => f.Span.StartLine == 6).Bytes;
        Assert.Equal("00 00 00 06 01 06 00 64 04 D2", ModbusFrames.ToHex(line6[2..]));
        var rx6 = events.OfType<FrameReceived>().First(f => f.Span.StartLine == 6).Bytes;
        Assert.Equal(line6, rx6);   // FC06 回應為請求的回音
        Assert.Equal(line6[..2], rx6[..2]);

        // 每個 TX 都有對應的 RX，transaction id 一致
        var frames = events.Where(e => e is FrameSent or FrameReceived).ToList();
        for (int i = 0; i + 1 < frames.Count; i += 2)
        {
            var tx = Assert.IsType<FrameSent>(frames[i]).Bytes;
            var rx = Assert.IsType<FrameReceived>(frames[i + 1]).Bytes;
            Assert.Equal(tx[..2], rx[..2]);
        }

        // FC16 寫 f32：MBAP + 10 00 C8 00 02 04 F5 C3 40 48
        var f32 = events.OfType<FrameSent>().First(f => f.Span.StartLine == 7).Bytes;
        Assert.Equal("00 00 00 0B 01 10 00 C8 00 02 04 F5 C3 40 48", ModbusFrames.ToHex(f32[2..]));
    }

    [Fact]
    public async Task Tcp_ExceptionResponse_IsReported()
    {
        await using var slave = new TcpSlave(store: new LimitedStore(limit: 1000));
        var interp = CreateReal($$"""
            connect tcp "127.0.0.1:{{slave.Port}}" timeout 500ms
            hr[0] = 1
            let a = hr[2000]
            log "{a}"
            """);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Failed, result.Status);
        var d = Assert.IsType<ModbusDiagnostic>(result.Error);
        Assert.Equal((RuntimeCodes.ModbusException, 3, (byte)3, (byte?)2), (d.Code, d.Span.StartLine, d.FunctionCode, d.ExceptionCode));
        var rx = interp.Events.Drain().OfType<FrameReceived>().Last().Bytes;
        Assert.Equal("83 02", ModbusFrames.ToHex(rx[^2..]));
    }

    [Fact]
    public async Task Tcp_BoundaryAddresses()
    {
        await using var slave = new TcpSlave();
        var interp = CreateReal($$"""
            connect tcp "127.0.0.1:{{slave.Port}}" timeout 500ms
            let a = hr[65535..65535]
            let b = hr[65530..65535]:f32
            log "{a}{b}"
            """);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Completed, result.Status);
    }

    [Fact]
    public async Task Tcp_Timeout_WhenUnitDoesNotAnswer()
    {
        await using var slave = new TcpSlave(unit: 1);
        var interp = CreateReal($"connect tcp \"127.0.0.1:{slave.Port}\" unit 7 timeout 300ms\nhr[0] = 1");
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(FinishStatus.Failed, result.Status);
        Assert.Equal(RuntimeCodes.ModbusTimeout, result.Error!.Code);
        Assert.Equal(2, result.Error.Span.StartLine);
    }

    [Fact]
    public async Task Tcp_ConnectRefused()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var interp = CreateReal($"connect tcp \"127.0.0.1:{port}\" timeout 500ms\nhr[0] = 1");
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((FinishStatus.Failed, RuntimeCodes.ConnectionError, 1), (result.Status, result.Error!.Code, result.Error.Span.StartLine));
    }

    // ───────────── RTU（in-memory serial） ─────────────

    [Fact]
    public async Task Rtu_OverInMemorySerial_FramesIncludeCrc()
    {
        var (masterEnd, slaveEnd) = InMemorySerial.CreatePair();
        var factory = new ModbusFactory();
        var network = factory.CreateRtuSlaveNetwork(slaveEnd);
        var store = new NModbus.Data.DefaultSlaveDataStore();
        network.AddSlave(factory.CreateSlave(3, store));
        using var cts = new CancellationTokenSource();
        var listen = Task.Run(() => network.ListenAsync(cts.Token));

        var transportFactory = new DelegateTransportFactory(_ => new NModbusTransport((_, _) => Task.FromResult<IStreamResource>(masterEnd)));
        var interp = new Interpreter(Compile("""
            connect rtu "COM9" baud 19200 parity E unit 3 timeout 1s
            hr[1] = 0x1234
            coil[2..4] = [ON, OFF, ON]
            log "{hr[1]} {coil[2..4]}"
            """), transportFactory);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        slaveEnd.Dispose();

        Assert.True(result.Status == FinishStatus.Completed, result.Error?.ToString());
        Assert.Equal(0x1234, store.HoldingRegisters.ReadPoints(1, 1)[0]);
        var events = interp.Events.Drain();
        Assert.Equal("4660 [ON, OFF, ON]", events.OfType<LogEmitted>().Single().Message);

        var tx = events.OfType<FrameSent>().First().Bytes;
        Assert.Equal(ModbusFrames.RtuAdu(3, ModbusFrames.WriteSingleRegisterRequest(1, 0x1234)), tx);
        Assert.Equal("03 06 00 01 12 34", ModbusFrames.ToHex(tx[..6]));
        foreach (var f in events.Where(e => e is FrameSent or FrameReceived))
        {
            var b = f is FrameSent s ? s.Bytes : ((FrameReceived)f).Bytes;
            var crc = ModbusFrames.Crc16(b.AsSpan(0, b.Length - 2));
            Assert.Equal((byte)crc, b[^2]);
            Assert.Equal((byte)(crc >> 8), b[^1]);
        }
    }

    private static string ExamplesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "examples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "examples");
    }
}

/// <summary>位址 ≥ limit 時回 Illegal Data Address 的 data store。</summary>
internal sealed class LimitedStore(ushort limit) : ISlaveDataStore
{
    private sealed class Source<T>(ushort limit) : IPointSource<T>
    {
        private readonly T[] _data = new T[65536];
        private void Check(ushort start, int n)
        {
            if (start + n > limit) throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalDataAddress);
        }
        public T[] ReadPoints(ushort startAddress, ushort numberOfPoints)
        {
            Check(startAddress, numberOfPoints);
            return _data.AsSpan(startAddress, numberOfPoints).ToArray();
        }
        public void WritePoints(ushort startAddress, T[] points)
        {
            Check(startAddress, points.Length);
            points.CopyTo(_data, startAddress);
        }
    }

    public IPointSource<bool> CoilDiscretes { get; } = new Source<bool>(limit);
    public IPointSource<bool> CoilInputs { get; } = new Source<bool>(limit);
    public IPointSource<ushort> HoldingRegisters { get; } = new Source<ushort>(limit);
    public IPointSource<ushort> InputRegisters { get; } = new Source<ushort>(limit);
}

/// <summary>一對互通的記憶體序列埠（取代 loopback 線）。</summary>
internal sealed class InMemorySerial : IStreamResource
{
    private readonly Queue<byte> _inbox = new();
    private InMemorySerial _peer = null!;
    private bool _disposed;

    public static (InMemorySerial a, InMemorySerial b) CreatePair()
    {
        var a = new InMemorySerial();
        var b = new InMemorySerial();
        a._peer = b;
        b._peer = a;
        return (a, b);
    }

    public int InfiniteTimeout => Timeout.Infinite;
    public int ReadTimeout { get; set; } = Timeout.Infinite;
    public int WriteTimeout { get; set; } = Timeout.Infinite;

    public void DiscardInBuffer()
    {
        lock (_inbox) _inbox.Clear();
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_inbox)
        {
            var deadline = ReadTimeout == Timeout.Infinite ? DateTime.MaxValue : DateTime.UtcNow.AddMilliseconds(ReadTimeout);
            while (_inbox.Count == 0)
            {
                if (_disposed) throw new IOException("closed");
                var remaining = deadline == DateTime.MaxValue ? 100 : (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) throw new TimeoutException("serial read timeout");
                Monitor.Wait(_inbox, Math.Min(remaining, 100));
            }
            int n = 0;
            while (n < count && _inbox.Count > 0) buffer[offset + n++] = _inbox.Dequeue();
            return n;
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_peer._inbox)
        {
            for (int i = 0; i < count; i++) _peer._inbox.Enqueue(buffer[offset + i]);
            Monitor.PulseAll(_peer._inbox);
        }
    }

    public void Dispose()
    {
        lock (_inbox)
        {
            _disposed = true;
            Monitor.PulseAll(_inbox);
        }
    }
}
