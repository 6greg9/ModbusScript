using System.IO.Ports;

namespace ModScript.Runtime.Transport;

public enum FrameDirection { Tx, Rx }

public enum ConnectionKind { Tcp, Rtu }

/// <summary>connect 陳述句的選項（已套用預設值）。</summary>
public sealed record ConnectOptions
{
    public ConnectionKind Kind { get; init; }
    /// <summary>TCP：host；RTU：序列埠名稱（如 COM3）。</summary>
    public string Target { get; init; } = "";
    public int Port { get; init; } = 502;
    public byte Unit { get; init; } = 1;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(1);
    public int BaudRate { get; init; } = 9600;
    public Parity Parity { get; init; } = Parity.None;
    public StopBits StopBits { get; init; } = StopBits.One;

    public override string ToString() => Kind == ConnectionKind.Tcp
        ? $"tcp {Target}:{Port} unit {Unit}"
        : $"rtu {Target} {BaudRate} {Parity.ToString()[0]} {(StopBits == StopBits.Two ? 2 : 1)} unit {Unit}";

    /// <summary>端點的鍵；相同的裝置共用同一個 transport（與 Analyzer.EndpointKey 相同的規則，D-049）。</summary>
    public string EndpointKey => Kind == ConnectionKind.Tcp
        ? $"tcp:{Target.ToLowerInvariant()}:{Port}"
        : "rtu:" + Target.Trim().ToUpperInvariant();

    /// <summary>共用 transport 時必須一致的設定（unit 以外）。</summary>
    public bool SameLinkSettings(ConnectOptions other) =>
        Kind == other.Kind && Timeout == other.Timeout
        && (Kind == ConnectionKind.Tcp || (BaudRate == other.BaudRate && Parity == other.Parity && StopBits == other.StopBits));

    /// <summary>共用 transport 時必須一致的設定（訊息用）。</summary>
    public string LinkSettingsText
    {
        get
        {
            var ms = $"timeout {(long)Timeout.TotalMilliseconds}ms";
            return Kind == ConnectionKind.Tcp
                ? ms
                : $"baud {BaudRate} parity {Parity.ToString()[0]} stopbits {(StopBits == StopBits.Two ? 2 : 1)} {ms}";
        }
    }
}

public interface IModbusTransport : IAsyncDisposable
{
    Task ConnectAsync(ConnectOptions options, CancellationToken ct);
    Task<bool[]> ReadCoilsAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<bool[]> ReadDiscreteInputsAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<ushort[]> ReadHoldingRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task<ushort[]> ReadInputRegistersAsync(byte unit, ushort start, ushort count, CancellationToken ct);
    Task WriteSingleCoilAsync(byte unit, ushort addr, bool value, CancellationToken ct);
    Task WriteMultipleCoilsAsync(byte unit, ushort start, bool[] values, CancellationToken ct);
    Task WriteSingleRegisterAsync(byte unit, ushort addr, ushort value, CancellationToken ct);
    Task WriteMultipleRegistersAsync(byte unit, ushort start, ushort[] values, CancellationToken ct);

    /// <summary>原始封包（RTU 含 CRC，TCP 含 MBAP header）。</summary>
    event Action<FrameDirection, byte[]>? Frame;
}

/// <summary>由 connect 陳述句建立 transport。端點相同的裝置共用同一個 transport，所以每個端點只呼叫一次（D-049）。</summary>
public interface ITransportFactory
{
    IModbusTransport Create(ConnectOptions options);
}

/// <summary>
/// transport factory 可以另外實作這個介面，在每次 connect 成功（含共用既有連線）時得知裝置綁到哪個端點。
/// 模擬裝置用它把 --set 的初始值放到對的 (端點, unit)。
/// </summary>
public interface IDeviceBindingListener
{
    /// <param name="device">裝置名稱；預設裝置為 null。</param>
    /// <param name="options">連線選項，Unit 為這個裝置的 unit。</param>
    void DeviceBound(string? device, ConnectOptions options);
}

public sealed class DelegateTransportFactory(Func<ConnectOptions, IModbusTransport> create) : ITransportFactory
{
    public IModbusTransport Create(ConnectOptions options) => create(options);
}

/// <summary>Slave 回傳 exception response（功能碼 | 0x80）。</summary>
public sealed class ModbusProtocolException(byte functionCode, byte exceptionCode)
    : Exception($"FC{functionCode:D2} exception {exceptionCode:D2} ({ModbusFunctionCodes.ExceptionName(exceptionCode)})")
{
    public byte FunctionCode { get; } = functionCode;
    public byte ExceptionCode { get; } = exceptionCode;
}

public static class ModbusFunctionCodes
{
    public const byte ReadCoils = 1;
    public const byte ReadDiscreteInputs = 2;
    public const byte ReadHoldingRegisters = 3;
    public const byte ReadInputRegisters = 4;
    public const byte WriteSingleCoil = 5;
    public const byte WriteSingleRegister = 6;
    public const byte WriteMultipleCoils = 15;
    public const byte WriteMultipleRegisters = 16;

    public static string ExceptionName(byte code) => code switch
    {
        1 => "Illegal Function",
        2 => "Illegal Data Address",
        3 => "Illegal Data Value",
        4 => "Slave Device Failure",
        5 => "Acknowledge",
        6 => "Slave Device Busy",
        8 => "Memory Parity Error",
        10 => "Gateway Path Unavailable",
        11 => "Gateway Target Device Failed To Respond",
        _ => "Unknown",
    };
}

/// <summary>Modbus PDU / ADU 組包工具（FakeTransport 用來產生與真實相同格式的封包）。</summary>
public static class ModbusFrames
{
    public static byte[] ReadRequest(byte fc, ushort start, ushort count) =>
        [fc, (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count];

    public static byte[] WriteSingleCoilRequest(ushort addr, bool value) =>
        [ModbusFunctionCodes.WriteSingleCoil, (byte)(addr >> 8), (byte)addr, (byte)(value ? 0xFF : 0x00), 0x00];

    public static byte[] WriteSingleRegisterRequest(ushort addr, ushort value) =>
        [ModbusFunctionCodes.WriteSingleRegister, (byte)(addr >> 8), (byte)addr, (byte)(value >> 8), (byte)value];

    public static byte[] WriteMultipleCoilsRequest(ushort start, bool[] values)
    {
        var packed = PackBits(values);
        var pdu = new byte[6 + packed.Length];
        pdu[0] = ModbusFunctionCodes.WriteMultipleCoils;
        pdu[1] = (byte)(start >> 8); pdu[2] = (byte)start;
        pdu[3] = (byte)(values.Length >> 8); pdu[4] = (byte)values.Length;
        pdu[5] = (byte)packed.Length;
        packed.CopyTo(pdu, 6);
        return pdu;
    }

    public static byte[] WriteMultipleRegistersRequest(ushort start, ushort[] values)
    {
        var pdu = new byte[6 + values.Length * 2];
        pdu[0] = ModbusFunctionCodes.WriteMultipleRegisters;
        pdu[1] = (byte)(start >> 8); pdu[2] = (byte)start;
        pdu[3] = (byte)(values.Length >> 8); pdu[4] = (byte)values.Length;
        pdu[5] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++)
        {
            pdu[6 + 2 * i] = (byte)(values[i] >> 8);
            pdu[7 + 2 * i] = (byte)values[i];
        }
        return pdu;
    }

    public static byte[] ReadBitsResponse(byte fc, bool[] values)
    {
        var packed = PackBits(values);
        return [fc, (byte)packed.Length, .. packed];
    }

    public static byte[] ReadRegistersResponse(byte fc, ushort[] values)
    {
        var pdu = new byte[2 + values.Length * 2];
        pdu[0] = fc;
        pdu[1] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++)
        {
            pdu[2 + 2 * i] = (byte)(values[i] >> 8);
            pdu[3 + 2 * i] = (byte)values[i];
        }
        return pdu;
    }

    public static byte[] WriteMultipleResponse(byte fc, ushort start, ushort count) =>
        [fc, (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count];

    public static byte[] ExceptionResponse(byte fc, byte code) => [(byte)(fc | 0x80), code];

    public static byte[] PackBits(bool[] values)
    {
        var packed = new byte[(values.Length + 7) / 8];
        for (int i = 0; i < values.Length; i++)
            if (values[i]) packed[i / 8] |= (byte)(1 << (i % 8));
        return packed;
    }

    /// <summary>Modbus TCP ADU：MBAP(transaction, protocol 0, length, unit) + PDU。</summary>
    public static byte[] TcpAdu(ushort transactionId, byte unit, byte[] pdu)
    {
        var adu = new byte[7 + pdu.Length];
        adu[0] = (byte)(transactionId >> 8); adu[1] = (byte)transactionId;
        adu[2] = 0; adu[3] = 0;
        var len = pdu.Length + 1;
        adu[4] = (byte)(len >> 8); adu[5] = (byte)len;
        adu[6] = unit;
        pdu.CopyTo(adu, 7);
        return adu;
    }

    /// <summary>Modbus RTU ADU：unit + PDU + CRC16（低位元組在前）。</summary>
    public static byte[] RtuAdu(byte unit, byte[] pdu)
    {
        var adu = new byte[pdu.Length + 3];
        adu[0] = unit;
        pdu.CopyTo(adu, 1);
        var crc = Crc16(adu.AsSpan(0, adu.Length - 2));
        adu[^2] = (byte)crc;
        adu[^1] = (byte)(crc >> 8);
        return adu;
    }

    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    public static string ToHex(byte[] bytes) => string.Join(' ', bytes.Select(b => b.ToString("X2")));
}
