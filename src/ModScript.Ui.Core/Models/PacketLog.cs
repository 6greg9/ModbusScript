using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ModScript.Runtime;
using ModScript.Runtime.Transport;

namespace ModScript.Ui.Core.Models;

/// <summary>一次 Modbus 交易（TX + 對應的 RX）。Device 為裝置名稱，預設裝置為 null（D-049）。</summary>
public sealed partial class PacketTransaction : ObservableObject
{
    public PacketTransaction(TimeSpan time, byte[] tx, string? device = null)
    {
        Time = time;
        Tx = tx;
        Device = device;
    }

    public TimeSpan Time { get; }
    public string? Device { get; }
    public bool HasDevice => Device is not null;
    /// <summary>封包旁顯示的裝置名稱；預設裝置不顯示。</summary>
    public string DeviceText => Device ?? "";
    public byte[] Tx { get; }
    public string TxHex => ModbusFrames.ToHex(Tx);
    public string TimeText => Time.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RxHex), nameof(IsException), nameof(ElapsedText), nameof(HasRx))]
    private byte[]? _rx;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ElapsedText))]
    private TimeSpan _elapsed;

    public bool HasRx => Rx is not null;
    public string RxHex => Rx is null ? "" : ModbusFrames.ToHex(Rx);
    public string ElapsedText => Rx is null ? "" : $"{Math.Round(Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)} ms";

    /// <summary>回應是 exception response（功能碼最高位元為 1）。</summary>
    public bool IsException => Rx is { } rx && (FunctionCodeOf(rx) & 0x80) != 0;

    /// <summary>判斷 TCP（MBAP 7 bytes）或 RTU（unit + fc）的功能碼位置。</summary>
    internal static byte FunctionCodeOf(byte[] adu)
    {
        if (adu.Length >= 8 && adu[2] == 0 && adu[3] == 0 && ((adu[4] << 8) | adu[5]) == adu.Length - 6)
            return adu[7];
        return adu.Length >= 2 ? adu[1] : (byte)0;
    }
}

/// <summary>
/// 同一行一次執行的封包。wait 的輪詢會收合成一組，標題顯示「×N，最後值」，
/// 只保留最後 <see cref="PacketLog.WaitHistory"/> 筆交易。
/// </summary>
public sealed partial class PacketGroup : ObservableObject
{
    public PacketGroup(int line, string lineText, TimeSpan time)
    {
        Line = line;
        LineText = lineText;
        Time = time;
    }

    public int Line { get; }
    public string LineText { get; }
    public TimeSpan Time { get; }
    public string TimeText => Time.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";
    public ObservableCollection<PacketTransaction> Transactions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(ShowTransactions))]
    private bool _isWait;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _pollCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string _lastValue = "";

    /// <summary>`wait … for` 的進度；沒有 for 為 null（D-052）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string? _held;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTransactions))]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _hasException;

    /// <summary>wait 群組預設收合。</summary>
    public bool ShowTransactions => !IsWait || IsExpanded;

    public string Summary => IsWait ? $"×{PollCount}，最後值 {LastValue}" + (Held is { } h ? $"，{h}" : "") : "";

    /// <summary>
    /// 複製用的文字：第一行「L行號  時間  原始碼  摘要」，下面每個交易一組 TX / RX（含收合中的輪詢封包）。換行用 CRLF。
    /// </summary>
    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append('L').Append(Line).Append("  ").Append(TimeText).Append("  ").Append(LineText);
        if (Summary.Length > 0) sb.Append("  ").Append(Summary);
        sb.Append("\r\n");
        foreach (var t in Transactions)
        {
            sb.Append("    TX ").Append(t.TxHex);
            if (t.HasDevice) sb.Append("  ").Append(t.DeviceText);
            sb.Append("\r\n");
            if (t.HasRx) sb.Append("    RX ").Append(t.RxHex).Append("  (").Append(t.ElapsedText).Append(")\r\n");
        }
        return sb.ToString();
    }

    public static string ToText(IEnumerable<PacketGroup> groups) => string.Concat(groups.Select(g => g.ToText()));
}

/// <summary>
/// 封包面板的資料：依行號分組、wait 收合、總交易數超過容量時丟最舊的（ring buffer，預設 10,000 筆）。
/// 只在單一執行緒（UI）使用。
/// </summary>
public sealed class PacketLog
{
    public const int DefaultCapacity = 10_000;
    public const int WaitHistory = 20;

    private PacketGroup? _last;
    private bool _newGroupPending = true;
    private DateTimeOffset? _start;

    public PacketLog(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
    public ObservableCollection<PacketGroup> Groups { get; } = new();

    /// <summary>目前保留的交易數。</summary>
    public int Count { get; private set; }

    /// <summary>自上次 Clear 以來的交易總數（含已丟棄的）。</summary>
    public long TotalTransactions { get; private set; }

    /// <summary>行號 → 原始碼文字（群組標題用）。</summary>
    public Func<int, string>? LineText { get; set; }

    public void Clear()
    {
        Groups.Clear();
        Count = 0;
        TotalTransactions = 0;
        _last = null;
        _newGroupPending = true;
        _start = null;
    }

    public void Apply(ExecEvent e)
    {
        switch (e)
        {
            case ScriptStarted s:
                _start = s.Time;
                _newGroupPending = true;
                break;
            case LineEntered:
                _newGroupPending = true;
                break;
            case FrameSent f:
            {
                var g = GroupFor(f.Span.StartLine, f.Time);
                g.Transactions.Add(new PacketTransaction(Rel(f.Time), f.Bytes, f.Device));
                Count++;
                TotalTransactions++;
                if (g.IsWait) TrimWait(g);
                TrimToCapacity();
                break;
            }
            case FrameReceived r:
            {
                var g = _last is { } lg && lg.Line == r.Span.StartLine ? lg : GroupFor(r.Span.StartLine, r.Time);
                var t = g.Transactions.LastOrDefault(x => x.Rx is null);
                if (t is null)
                {
                    t = new PacketTransaction(Rel(r.Time), [], r.Device);
                    g.Transactions.Add(t);
                    Count++;
                    TotalTransactions++;
                }
                t.Elapsed = r.Elapsed;
                t.Rx = r.Bytes;
                if (t.IsException) g.HasException = true;
                TrimToCapacity();
                break;
            }
            case LineWaiting w:
            {
                if (_last is { } g && g.Line == w.Span.StartLine)
                {
                    g.IsWait = true;
                    g.PollCount = w.PollCount;
                    g.LastValue = w.LastValue;
                    g.Held = ValueFormatter.HeldText(w);
                    TrimWait(g);
                }
                break;
            }
        }
    }

    private TimeSpan Rel(DateTimeOffset t) => _start is { } s ? t - s : TimeSpan.Zero;

    private PacketGroup GroupFor(int line, DateTimeOffset time)
    {
        if (_last is null || _newGroupPending || _last.Line != line)
        {
            _last = new PacketGroup(line, LineText?.Invoke(line) ?? "", Rel(time));
            Groups.Add(_last);
            _newGroupPending = false;
        }
        return _last;
    }

    private void TrimWait(PacketGroup g)
    {
        while (g.Transactions.Count > WaitHistory)
        {
            g.Transactions.RemoveAt(0);
            Count--;
        }
    }

    private void TrimToCapacity()
    {
        while (Count > Capacity && Groups.Count > 0)
        {
            var first = Groups[0];
            if (first.Transactions.Count > 0)
            {
                first.Transactions.RemoveAt(0);
                Count--;
            }
            if (first.Transactions.Count == 0 && !ReferenceEquals(first, _last))
                Groups.RemoveAt(0);
            else if (first.Transactions.Count == 0) break;
        }
    }
}
