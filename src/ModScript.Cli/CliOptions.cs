using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModScript.Language;
using ModScript.Runtime.Transport;

namespace ModScript.Cli;

/// <summary>命令列選項。</summary>
public sealed record CliOptions(string Path, bool Trace, bool Json, bool Simulate, IReadOnlyList<SimPreset> Presets)
{
    /// <summary>寫入 log 檔（--log、--log=路徑、--log-trace，D-046）。</summary>
    public bool Log { get; init; }

    /// <summary>--log=路徑：檔案（*.log）或資料夾；null 為執行檔目錄下的 logs\。</summary>
    public string? LogPath { get; init; }

    /// <summary>--log-trace：log 檔包含封包。</summary>
    public bool LogTrace { get; init; }

    public static bool TryParse(string command, List<string> args, out CliOptions options, out string? error)
    {
        options = null!;
        error = null;
        if (command is not ("check" or "run")) { error = $"未知的命令：{command}"; return false; }

        bool trace = false, json = false, sim = false, log = false, logTrace = false;
        string? logPath = null;
        var presets = new List<SimPreset>();
        string? path = null;
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--log": log = true; break;
                case "--log-trace": log = true; logTrace = true; break;
                case var _ when a.StartsWith("--log=", StringComparison.Ordinal):
                    logPath = a["--log=".Length..].Trim('"');
                    if (logPath.Length == 0) { error = "--log= 後面要接檔案或資料夾，例如 --log=D:\\logs"; return false; }
                    log = true;
                    break;
                case "--trace": trace = true; break;
                case "--json": json = true; break;
                case "--sim": sim = true; break;
                case "--set":
                    if (i + 1 >= args.Count) { error = "--set 需要一個值，例如 --set hr[10]=5"; return false; }
                    if (!SimPreset.TryParse(args[++i], out var p, out error)) return false;
                    presets.Add(p);
                    break;
                default:
                    if (a.StartsWith('-')) { error = $"未知的選項：{a}"; return false; }
                    if (path is not null) { error = "只能指定一個 script 檔"; return false; }
                    path = a;
                    break;
            }
        }
        if (path is null) { error = "缺少 script 檔路徑"; return false; }
        if (command == "check" && (trace || sim || presets.Count > 0 || log)) { error = "--trace、--sim、--set、--log 只能用在 run"; return false; }
        if (command == "run" && json) { error = "--json 只能用在 check"; return false; }
        if (presets.Count > 0 && !sim) { error = "--set 需要搭配 --sim"; return false; }

        options = new CliOptions(path, trace, json, sim, presets) { Log = log, LogPath = logPath, LogTrace = logTrace };
        return true;
    }
}

/// <summary>
/// 模擬裝置的初始值：coil/di = ON|OFF|1|0，hr/ir = -32768–65535（負數以 16 位元二補數存入）。
/// Device 為裝置前綴（plc.hr[0]=5）；沒有前綴時是預設裝置（D-049）。
/// </summary>
public sealed record SimPreset(string Space, ushort Address, ushort Value, string? Device = null)
{
    private static readonly Regex Pattern = new(@"^(?:([A-Za-z_][A-Za-z_0-9]*)\.)?(coil|di|hr|ir)\[(\d+)\]=(.+)$", RegexOptions.CultureInvariant);

    public static bool TryParse(string text, out SimPreset preset, out string? error)
    {
        preset = null!;
        error = null;
        var m = Pattern.Match(text.Replace(" ", ""));
        if (!m.Success)
        {
            error = $"--set 格式錯誤：{text}（例如 hr[10]=1234、coil[0]=ON、plc.hr[0]=5）";
            return false;
        }
        var device = m.Groups[1].Success ? m.Groups[1].Value : null;
        var space = m.Groups[2].Value;
        if (!ushort.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var addr))
        {
            error = $"--set 位址超出 0–65535：{text}";
            return false;
        }
        var raw = m.Groups[4].Value;
        ushort value;
        if (space is "coil" or "di")
        {
            switch (raw.ToUpperInvariant())
            {
                case "ON" or "1" or "TRUE": value = 1; break;
                case "OFF" or "0" or "FALSE": value = 0; break;
                default:
                    error = $"--set {space} 的值必須是 ON/OFF/1/0：{text}";
                    return false;
            }
        }
        else
        {
            long v;
            bool ok = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? long.TryParse(raw.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)
                : long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v);
            if (!ok || v is < -32768 or > 65535)
            {
                error = $"--set {space} 的值必須是 -32768–65535 的整數：{text}";
                return false;
            }
            value = (ushort)(v < 0 ? (short)v : v);
        }
        preset = new SimPreset(space, addr, value, device);
        return true;
    }

    public void ApplyTo(FakeMemory memory)
    {
        switch (Space)
        {
            case "coil": memory.Coils[Address] = Value != 0; break;
            case "di": memory.DiscreteInputs[Address] = Value != 0; break;
            case "hr": memory.HoldingRegisters[Address] = Value; break;
            default: memory.InputRegisters[Address] = Value; break;
        }
    }

    public override string ToString()
    {
        var prefix = Device is null ? "" : Device + ".";
        return Space is "coil" or "di"
            ? $"{prefix}{Space}[{Address}]={(Value != 0 ? "ON" : "OFF")}"
            : $"{prefix}{Space}[{Address}]={Value}";
    }
}

/// <summary>check --json 的輸出格式。</summary>
public static class DiagnosticsJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Serialize(string file, IReadOnlyList<Diagnostic> diagnostics) =>
        JsonSerializer.Serialize(new
        {
            file,
            ok = !diagnostics.Any(d => d.IsError),
            errors = diagnostics.Count(d => d.IsError),
            warnings = diagnostics.Count(d => d.Severity == Severity.Warning),
            diagnostics = diagnostics.Select(d => new
            {
                severity = d.Severity.ToString().ToLowerInvariant(),
                code = d.Code,
                message = d.Message,
                line = d.Span.StartLine,
                column = d.Span.StartCol,
                endLine = d.Span.EndLine,
                endColumn = d.Span.EndCol,
            }),
        }, Options);
}
