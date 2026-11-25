using System.IO.Ports;
using System.Net.Sockets;
using NModbus;
using NModbus.IO;

namespace ModScript.Runtime.Transport;

/// <summary>
/// 以 NModbus 實作的 transport。原始封包由包在 NModbus 外層的 <see cref="CapturingStreamResource"/> 攔截：
/// Write 即為 TX；一次交易期間的所有 Read 合併為 RX（TCP 含 MBAP，RTU 含 CRC）。
/// 不重試（Retries = 0）。進行中的交易不會被 Stop 中斷，最長等到 timeout（見 docs/decisions.md）。
/// 逾時後的下一筆交易開始前先清空接收緩衝區（D-044）。
/// </summary>
public sealed class NModbusTransport : IModbusTransport
{
    private readonly Func<ConnectOptions, CancellationToken, Task<IStreamResource>>? _streamFactory;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private CapturingStreamResource? _stream;
    private IModbusMaster? _master;
    private IDisposable? _owned;
    private bool _discardBeforeNext;

    /// <param name="streamFactory">
    /// 自訂底層串流（測試用的 in-memory serial 等）。null 時 TCP 用 TcpClient、RTU 用 System.IO.Ports.SerialPort。
    /// </param>
    public NModbusTransport(Func<ConnectOptions, CancellationToken, Task<IStreamResource>>? streamFactory = null)
        => _streamFactory = streamFactory;

    public event Action<FrameDirection, byte[]>? Frame;

    public async Task ConnectAsync(ConnectOptions options, CancellationToken ct)
    {
        IStreamResource inner;
        if (_streamFactory is not null)
        {
            inner = await _streamFactory(options, ct).ConfigureAwait(false);
        }
        else if (options.Kind == ConnectionKind.Tcp)
        {
            var client = new TcpClient { NoDelay = true };
            try
            {
                await client.ConnectAsync(options.Target, options.Port, ct).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            inner = new NetworkStreamResource(client);
        }
        else
        {
            var port = new SerialPort(options.Target, options.BaudRate, options.Parity, 8, options.StopBits);
            try { port.Open(); }
            catch { port.Dispose(); throw; }
            inner = new SerialPortStreamResource(port);
        }

        _owned = inner;
        _stream = new CapturingStreamResource(inner, bytes => Frame?.Invoke(FrameDirection.Tx, bytes));
        var factory = new ModbusFactory();
        _master = options.Kind == ConnectionKind.Tcp ? factory.CreateIpMaster(_stream) : factory.CreateRtuMaster(_stream);
        var ms = (int)Math.Clamp(options.Timeout.TotalMilliseconds, 1, int.MaxValue);
        _master.Transport.ReadTimeout = ms;
        _master.Transport.WriteTimeout = ms;
        _master.Transport.Retries = 0;
        _master.Transport.RetryOnOldResponseThreshold = 0;
        _master.Transport.SlaveBusyUsesRetryCount = false;
        _master.Transport.WaitToRetryMilliseconds = 0;
    }

    private async Task<T> Run<T>(Func<IModbusMaster, T> op, CancellationToken ct)
    {
        var master = _master ?? throw new InvalidOperationException("尚未連線");
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (_discardBeforeNext)
            {
                // 上一筆逾時：遲到的回應可能還在緩衝區，先清掉，避免被當成這一筆的回應（D-044）
                _discardBeforeNext = false;
                try { _stream!.DiscardInBuffer(); } catch { /* 清不掉時交給這一筆交易自己報錯 */ }
            }
            _stream!.BeginTransaction();
            try
            {
                return await Task.Run(() => op(master), CancellationToken.None).ConfigureAwait(false);
            }
            catch (SlaveException ex)
            {
                // NModbus 回報的是回應中的功能碼（已 | 0x80），還原為原始功能碼
                throw new ModbusProtocolException((byte)(ex.FunctionCode & 0x7F), ex.SlaveExceptionCode);
            }
            catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut })
            {
                _discardBeforeNext = true;
                throw new TimeoutException(ex.Message, ex);
            }
            catch (TimeoutException)
            {
                _discardBeforeNext = true;
                throw;
            }
            finally
            {
                var rx = _stream.EndTransaction();
                if (rx.Length > 0) Frame?.Invoke(FrameDirection.Rx, rx);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<bool[]> ReadCoilsAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        Run(m => m.ReadCoils(unit, start, count), ct);

    public Task<bool[]> ReadDiscreteInputsAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        Run(m => m.ReadInputs(unit, start, count), ct);

    public Task<ushort[]> ReadHoldingRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        Run(m => m.ReadHoldingRegisters(unit, start, count), ct);

    public Task<ushort[]> ReadInputRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        Run(m => m.ReadInputRegisters(unit, start, count), ct);

    public Task WriteSingleCoilAsync(byte unit, ushort addr, bool value, CancellationToken ct) =>
        Run(m => { m.WriteSingleCoil(unit, addr, value); return 0; }, ct);

    public Task WriteMultipleCoilsAsync(byte unit, ushort start, bool[] values, CancellationToken ct) =>
        Run(m => { m.WriteMultipleCoils(unit, start, values); return 0; }, ct);

    public Task WriteSingleRegisterAsync(byte unit, ushort addr, ushort value, CancellationToken ct) =>
        Run(m => { m.WriteSingleRegister(unit, addr, value); return 0; }, ct);

    public Task WriteMultipleRegistersAsync(byte unit, ushort start, ushort[] values, CancellationToken ct) =>
        Run(m => { m.WriteMultipleRegisters(unit, start, values); return 0; }, ct);

    public ValueTask DisposeAsync()
    {
        try { _master?.Dispose(); } catch { }
        try { _owned?.Dispose(); } catch { }
        _master = null;
        _lock.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>包住底層串流，回報寫出的位元組（TX），並累積一次交易中讀到的位元組（RX）。</summary>
public sealed class CapturingStreamResource(IStreamResource inner, Action<byte[]> onWrite) : IStreamResource
{
    private readonly object _gate = new();
    private readonly MemoryStream _rx = new();

    public int InfiniteTimeout => inner.InfiniteTimeout;
    public int ReadTimeout { get => inner.ReadTimeout; set => inner.ReadTimeout = value; }
    public int WriteTimeout { get => inner.WriteTimeout; set => inner.WriteTimeout = value; }

    public void BeginTransaction() { lock (_gate) _rx.SetLength(0); }

    public byte[] EndTransaction()
    {
        lock (_gate)
        {
            var b = _rx.ToArray();
            _rx.SetLength(0);
            return b;
        }
    }

    public void DiscardInBuffer() => inner.DiscardInBuffer();

    public int Read(byte[] buffer, int offset, int count)
    {
        var n = inner.Read(buffer, offset, count);
        if (n > 0) lock (_gate) _rx.Write(buffer, offset, n);
        return n;
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        onWrite(buffer.AsSpan(offset, count).ToArray());
        inner.Write(buffer, offset, count);
    }

    public void Dispose() => inner.Dispose();
}

/// <summary>TcpClient 的 IStreamResource。</summary>
public sealed class NetworkStreamResource(TcpClient client) : IStreamResource
{
    private readonly NetworkStream _stream = client.GetStream();

    public int InfiniteTimeout => Timeout.Infinite;
    public int ReadTimeout { get => _stream.ReadTimeout; set => _stream.ReadTimeout = value; }
    public int WriteTimeout { get => _stream.WriteTimeout; set => _stream.WriteTimeout = value; }

    public void DiscardInBuffer()
    {
        var buf = new byte[256];
        while (client.Available > 0 && _stream.Read(buf, 0, buf.Length) > 0) { }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var n = _stream.Read(buffer, offset, count);
        if (n == 0) throw new IOException("連線已被對方關閉");
        return n;
    }

    public void Write(byte[] buffer, int offset, int count) => _stream.Write(buffer, offset, count);

    public void Dispose()
    {
        _stream.Dispose();
        client.Dispose();
    }
}

/// <summary>System.IO.Ports.SerialPort 的 IStreamResource。</summary>
public sealed class SerialPortStreamResource(SerialPort port) : IStreamResource
{
    public int InfiniteTimeout => SerialPort.InfiniteTimeout;
    public int ReadTimeout { get => port.ReadTimeout; set => port.ReadTimeout = value; }
    public int WriteTimeout { get => port.WriteTimeout; set => port.WriteTimeout = value; }
    public void DiscardInBuffer() => port.DiscardInBuffer();
    public int Read(byte[] buffer, int offset, int count) => port.Read(buffer, offset, count);
    public void Write(byte[] buffer, int offset, int count) => port.Write(buffer, offset, count);
    public void Dispose() => port.Dispose();
}

/// <summary>預設的 transport factory：每次 connect 建立一個 <see cref="NModbusTransport"/>。</summary>
public sealed class NModbusTransportFactory : ITransportFactory
{
    public IModbusTransport Create(ConnectOptions options) => new NModbusTransport();
}
