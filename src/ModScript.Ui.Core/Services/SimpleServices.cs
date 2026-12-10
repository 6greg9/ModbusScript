using System.Text;
using ModScript.Language;
using ModScript.Runtime.Transport;

namespace ModScript.Ui.Core.Services;

public sealed class ScriptCheckService : IScriptCheckService
{
    public Task<ParseResult> CheckAsync(string source, CancellationToken ct = default) =>
        Task.Run(() => ScriptCompiler.Compile(source), ct);
}

public sealed class ScriptFileService : IScriptFileService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<string> LoadAsync(string path, CancellationToken ct = default) =>
        await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);   // 自動略過 BOM

    public Task SaveAsync(string path, string text, CancellationToken ct = default) =>
        File.WriteAllTextAsync(path, text, Utf8NoBom, ct);
}

/// <summary>
/// Device → NModbus；Simulated → 每次執行一組新的模擬裝置（記憶體依端點與 unit 分開，
/// 同一次執行內重新 connect 仍是同一台裝置，D-049）。
/// </summary>
public sealed class TransportProvider : ITransportProvider
{
    private readonly Func<SimulatedNetwork> _createSimulated;

    public TransportProvider(Func<SimulatedNetwork>? createSimulated = null) =>
        _createSimulated = createSimulated ?? (() => new SimulatedNetwork { Latency = TimeSpan.FromMilliseconds(2) });

    public SimulatedNetwork? Simulation { get; private set; }

    public ITransportFactory Get(TransportMode mode)
    {
        if (mode == TransportMode.Device) return new NModbusTransportFactory();
        return Simulation = _createSimulated();
    }
}
