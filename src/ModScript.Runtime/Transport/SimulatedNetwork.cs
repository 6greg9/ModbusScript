namespace ModScript.Runtime.Transport;

/// <summary>
/// 模擬裝置（CLI 的 --sim、GUI 的「模擬裝置」）：每個端點建立一個 <see cref="FakeTransport"/>，
/// 記憶體依 (端點, unit) 分開，所以能模擬共用 RTU 埠的多台裝置；同一次執行內重新 connect 仍是同一台裝置（D-049）。
/// 初始值（--set）在裝置第一次 connect 時放進它的 (端點, unit)。
/// </summary>
public sealed class SimulatedNetwork : ITransportFactory, IDeviceBindingListener
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Endpoint, byte Unit), FakeMemory> _memory = new();
    private readonly Dictionary<string, (string Endpoint, byte Unit)> _bindings = new();
    private readonly List<(string? Device, Action<FakeMemory> Apply)> _presets = new();
    private readonly HashSet<string> _applied = new();
    private readonly List<FakeTransport> _transports = new();

    /// <summary>每次請求的延遲（模擬往返時間）。</summary>
    public TimeSpan Latency { get; init; }

    /// <summary>已建立的 transport（每個端點每次開啟一個）。</summary>
    public IReadOnlyList<FakeTransport> Transports { get { lock (_gate) return _transports.ToList(); } }

    /// <summary>端點（<see cref="ConnectOptions.EndpointKey"/>）上某個 unit 的記憶體；沒有時建立。</summary>
    public FakeMemory Memory(string endpointKey, byte unit)
    {
        lock (_gate)
        {
            if (!_memory.TryGetValue((endpointKey, unit), out var m))
                _memory[(endpointKey, unit)] = m = new FakeMemory();
            return m;
        }
    }

    /// <summary>裝置（預設裝置為 null）最後一次 connect 綁到的記憶體；還沒 connect 過時為 null。</summary>
    public FakeMemory? MemoryOf(string? device)
    {
        lock (_gate)
            return _bindings.TryGetValue(device ?? "", out var b) ? Memory(b.Endpoint, b.Unit) : null;
    }

    /// <summary>加入初始值：裝置（預設裝置為 null）第一次 connect 時套用。</summary>
    public void AddPreset(string? device, Action<FakeMemory> apply)
    {
        lock (_gate) _presets.Add((device, apply));
    }

    /// <summary>有初始值、但這次執行沒有 connect 過的裝置（預設裝置為 null）。</summary>
    public IReadOnlyList<string?> UnappliedPresetDevices
    {
        get { lock (_gate) return _presets.Select(p => p.Device).Distinct().Where(d => !_applied.Contains(d ?? "")).ToList(); }
    }

    public IModbusTransport Create(ConnectOptions options)
    {
        var endpoint = options.EndpointKey;
        var t = new FakeTransport(unit => Memory(endpoint, unit)) { Latency = Latency };
        lock (_gate) _transports.Add(t);
        return t;
    }

    public void DeviceBound(string? device, ConnectOptions options)
    {
        var key = device ?? "";
        lock (_gate)
        {
            _bindings[key] = (options.EndpointKey, options.Unit);
            if (!_applied.Add(key)) return;   // 重新 connect 不再套用，保留 script 寫入的值
            var memory = Memory(options.EndpointKey, options.Unit);
            foreach (var p in _presets.Where(p => (p.Device ?? "") == key)) p.Apply(memory);
        }
    }
}
