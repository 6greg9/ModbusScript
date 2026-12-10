namespace ModScript.Runtime.Transport;

/// <summary>FakeTransport 收到的一次請求。</summary>
public sealed record FakeCall(byte FunctionCode, byte Unit, ushort Start, ushort Count, object? Values = null);

/// <summary>一台模擬裝置（一個 unit）的四個位址空間。</summary>
public sealed class FakeMemory
{
    public bool[] Coils { get; } = new bool[65536];
    public bool[] DiscreteInputs { get; } = new bool[65536];
    public ushort[] HoldingRegisters { get; } = new ushort[65536];
    public ushort[] InputRegisters { get; } = new ushort[65536];
}

/// <summary>
/// 記憶體內的 Modbus 裝置：四個位址空間、可預設值、可注入延遲與 exception code、記錄所有呼叫。
/// 也會產生與 Modbus TCP 相同格式的 TX/RX 封包，讓 trace 與事件測試有實際 bytes。
/// 預設所有 unit 共用同一份記憶體；以 <see cref="FakeTransport(Func{byte, FakeMemory})"/> 建立時依 unit 分開（模擬裝置，D-049）。
/// </summary>
public sealed class FakeTransport : IModbusTransport
{
    private readonly object _gate = new();
    private readonly Dictionary<(byte fc, ushort start), byte> _exceptions = new();
    private readonly Func<byte, FakeMemory> _memory;
    private ushort _transactionId;

    /// <summary>所有 unit 共用一份記憶體。</summary>
    public FakeTransport()
    {
        var shared = new FakeMemory();
        _memory = _ => shared;
    }

    /// <summary>每個 unit 的記憶體由 <paramref name="memoryOfUnit"/> 提供。</summary>
    public FakeTransport(Func<byte, FakeMemory> memoryOfUnit) => _memory = memoryOfUnit;

    /// <summary>指定 unit 的記憶體。</summary>
    public FakeMemory Memory(byte unit) => _memory(unit);

    /// <summary>連線時指定的 unit（沒有連線時為 1）的記憶體。</summary>
    private FakeMemory Default => _memory(ConnectedWith?.Unit ?? 1);

    public bool[] Coils => Default.Coils;
    public bool[] DiscreteInputs => Default.DiscreteInputs;
    public ushort[] HoldingRegisters => Default.HoldingRegisters;
    public ushort[] InputRegisters => Default.InputRegisters;

    public List<FakeCall> Calls { get; } = new();
    public ConnectOptions? ConnectedWith { get; private set; }
    public bool IsDisposed { get; private set; }
    public int ConnectCount { get; private set; }

    /// <summary>每次請求的延遲（模擬往返時間），會遵守 CancellationToken。</summary>
    public TimeSpan Latency { get; set; } = TimeSpan.Zero;

    /// <summary>每次請求處理前呼叫（可在這裡改變裝置狀態，例如模擬 wait 的條件成立）。</summary>
    public Action<FakeCall>? BeforeRequest { get; set; }

    /// <summary>設成 true 時請求逾時（丟 TimeoutException）。</summary>
    public bool SimulateTimeout { get; set; }

    /// <summary>設成 true 時請求失敗，如同連線被對方關閉（丟 IOException）。</summary>
    public bool SimulateDisconnect { get; set; }

    /// <summary>ConnectAsync 失敗時要丟的例外。</summary>
    public Exception? ConnectFailure { get; set; }

    /// <summary>每次 ConnectAsync 開始時呼叫（參數為第幾次連線，從 1 起算），可用來改變 ConnectFailure 等狀態。</summary>
    public Action<int>? BeforeConnect { get; set; }

    public event Action<FrameDirection, byte[]>? Frame;

    /// <summary>指定功能碼 + 起始位址時回 exception response。</summary>
    public void InjectException(byte functionCode, ushort start, byte exceptionCode)
    {
        lock (_gate) _exceptions[(functionCode, start)] = exceptionCode;
    }

    public void ClearExceptions()
    {
        lock (_gate) _exceptions.Clear();
    }

    public IEnumerable<FakeCall> CallsFor(byte fc) { lock (_gate) return Calls.Where(c => c.FunctionCode == fc).ToList(); }

    public Task ConnectAsync(ConnectOptions options, CancellationToken ct)
    {
        ConnectCount++;
        BeforeConnect?.Invoke(ConnectCount);
        if (ConnectFailure is not null) throw ConnectFailure;
        ConnectedWith = options;
        IsDisposed = false;
        return Task.CompletedTask;
    }

    private async Task<T> Transact<T>(FakeCall call, byte[] requestPdu, Func<(T result, byte[] pdu)> handle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ushort tid;
        lock (_gate)
        {
            Calls.Add(call);
            tid = ++_transactionId;
        }
        Frame?.Invoke(FrameDirection.Tx, ModbusFrames.TcpAdu(tid, call.Unit, requestPdu));
        BeforeRequest?.Invoke(call);
        if (Latency > TimeSpan.Zero) await Task.Delay(Latency, ct).ConfigureAwait(false);
        if (SimulateTimeout) throw new TimeoutException("FakeTransport 模擬逾時");
        if (SimulateDisconnect) throw new IOException("連線已被對方關閉");

        byte? ex;
        lock (_gate) ex = _exceptions.TryGetValue((call.FunctionCode, call.Start), out var code) ? code : null;
        if (ex is { } e)
        {
            Frame?.Invoke(FrameDirection.Rx, ModbusFrames.TcpAdu(tid, call.Unit, ModbusFrames.ExceptionResponse(call.FunctionCode, e)));
            throw new ModbusProtocolException(call.FunctionCode, e);
        }
        T result;
        byte[] pdu;
        lock (_gate) (result, pdu) = handle();
        Frame?.Invoke(FrameDirection.Rx, ModbusFrames.TcpAdu(tid, call.Unit, pdu));
        return result;
    }

    private static void CheckRange(byte fc, ushort start, int count)
    {
        if (start + count > 65536) throw new ModbusProtocolException(fc, 2);
    }

    public Task<bool[]> ReadCoilsAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        ReadBits(ModbusFunctionCodes.ReadCoils, _memory(unit).Coils, unit, start, count, ct);

    public Task<bool[]> ReadDiscreteInputsAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        ReadBits(ModbusFunctionCodes.ReadDiscreteInputs, _memory(unit).DiscreteInputs, unit, start, count, ct);

    public Task<ushort[]> ReadHoldingRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        ReadRegs(ModbusFunctionCodes.ReadHoldingRegisters, _memory(unit).HoldingRegisters, unit, start, count, ct);

    public Task<ushort[]> ReadInputRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct) =>
        ReadRegs(ModbusFunctionCodes.ReadInputRegisters, _memory(unit).InputRegisters, unit, start, count, ct);

    private Task<bool[]> ReadBits(byte fc, bool[] store, byte unit, ushort start, ushort count, CancellationToken ct) =>
        Transact(new FakeCall(fc, unit, start, count), ModbusFrames.ReadRequest(fc, start, count), () =>
        {
            CheckRange(fc, start, count);
            var v = store.AsSpan(start, count).ToArray();
            return (v, ModbusFrames.ReadBitsResponse(fc, v));
        }, ct);

    private Task<ushort[]> ReadRegs(byte fc, ushort[] store, byte unit, ushort start, ushort count, CancellationToken ct) =>
        Transact(new FakeCall(fc, unit, start, count), ModbusFrames.ReadRequest(fc, start, count), () =>
        {
            CheckRange(fc, start, count);
            var v = store.AsSpan(start, count).ToArray();
            return (v, ModbusFrames.ReadRegistersResponse(fc, v));
        }, ct);

    public Task WriteSingleCoilAsync(byte unit, ushort addr, bool value, CancellationToken ct)
    {
        var req = ModbusFrames.WriteSingleCoilRequest(addr, value);
        return Transact(new FakeCall(ModbusFunctionCodes.WriteSingleCoil, unit, addr, 1, value), req, () =>
        {
            _memory(unit).Coils[addr] = value;
            return (0, req);
        }, ct);
    }

    public Task WriteMultipleCoilsAsync(byte unit, ushort start, bool[] values, CancellationToken ct)
    {
        const byte fc = ModbusFunctionCodes.WriteMultipleCoils;
        return Transact(new FakeCall(fc, unit, start, (ushort)values.Length, values.ToArray()),
            ModbusFrames.WriteMultipleCoilsRequest(start, values), () =>
            {
                CheckRange(fc, start, values.Length);
                values.CopyTo(_memory(unit).Coils, start);
                return (0, ModbusFrames.WriteMultipleResponse(fc, start, (ushort)values.Length));
            }, ct);
    }

    public Task WriteSingleRegisterAsync(byte unit, ushort addr, ushort value, CancellationToken ct)
    {
        var req = ModbusFrames.WriteSingleRegisterRequest(addr, value);
        return Transact(new FakeCall(ModbusFunctionCodes.WriteSingleRegister, unit, addr, 1, value), req, () =>
        {
            _memory(unit).HoldingRegisters[addr] = value;
            return (0, req);
        }, ct);
    }

    public Task WriteMultipleRegistersAsync(byte unit, ushort start, ushort[] values, CancellationToken ct)
    {
        const byte fc = ModbusFunctionCodes.WriteMultipleRegisters;
        return Transact(new FakeCall(fc, unit, start, (ushort)values.Length, values.ToArray()),
            ModbusFrames.WriteMultipleRegistersRequest(start, values), () =>
            {
                CheckRange(fc, start, values.Length);
                values.CopyTo(_memory(unit).HoldingRegisters, start);
                return (0, ModbusFrames.WriteMultipleResponse(fc, start, (ushort)values.Length));
            }, ct);
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        return ValueTask.CompletedTask;
    }
}
