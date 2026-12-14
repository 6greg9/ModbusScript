using System.Globalization;
using System.Text;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Runtime.Logging;
using ModScript.Runtime.Transport;

namespace ModScript.Cli;

/// <summary>
/// modscript check / run。與 Console 解耦，方便測試。
/// 結束代碼：0 Completed、1 Failed、2 Stopped、3 靜態檢查錯誤、4 參數或檔案錯誤。
/// </summary>
public sealed class CliApp(TextWriter stdout, TextWriter stderr)
{
    public const int ExitCompleted = 0;
    public const int ExitFailed = 1;
    public const int ExitStopped = 2;
    public const int ExitCheckErrors = 3;
    public const int ExitUsage = 4;

    /// <summary>測試可替換 transport（預設 NModbus）。</summary>
    public ITransportFactory TransportFactory { get; init; } = new NModbusTransportFactory();

    /// <summary>run 開始時呼叫（Program 用來接上 Ctrl+C）。</summary>
    public Action<ExecutionControl>? OnRunStarted { get; init; }

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(args.Length == 0 ? stderr : stdout);
            return args.Length == 0 ? ExitUsage : ExitCompleted;
        }
        if (args[0] is "--version" or "-v")
        {
            stdout.WriteLine($"modscript {typeof(CliApp).Assembly.GetName().Version?.ToString(3)}");
            return ExitCompleted;
        }

        var command = args[0];
        if (command == "fmt") return await FormatAsync(args.Skip(1).ToList());
        if (!CliOptions.TryParse(command, args.Skip(1).ToList(), out var opts, out var error))
        {
            if (error is not null) stderr.WriteLine(error);
            PrintUsage(stderr);
            return ExitUsage;
        }

        var path = opts.Path;
        string source;
        try
        {
            source = await File.ReadAllTextAsync(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"無法讀取 {path}：{ex.Message}");
            return ExitUsage;
        }

        var lines = source.Replace("\r\n", "\n").Split('\n');
        var compiled = ScriptCompiler.Compile(source);

        if (opts.Json)
        {
            stdout.WriteLine(DiagnosticsJson.Serialize(path, compiled.Diagnostics));
            return compiled.HasErrors ? ExitCheckErrors : ExitCompleted;
        }

        foreach (var d in compiled.Diagnostics) PrintDiagnostic(path, d, lines);

        if (compiled.HasErrors)
        {
            var n = compiled.Diagnostics.Count(d => d.IsError);
            stderr.WriteLine($"靜態檢查失敗：{n} 個錯誤");
            return ExitCheckErrors;
        }
        if (command == "check")
        {
            var w = compiled.Diagnostics.Count(d => d.Severity == Severity.Warning);
            stdout.WriteLine(w == 0 ? "檢查通過" : $"檢查通過（{w} 個警告）");
            return ExitCompleted;
        }

        var factory = TransportFactory;
        SimulatedNetwork? sim = null;
        if (opts.Simulate)
        {
            sim = new SimulatedNetwork();
            foreach (var p in opts.Presets) sim.AddPreset(p.Device, p.ApplyTo);
            factory = sim;
            stderr.WriteLine(opts.Presets.Count == 0
                ? "（模擬裝置：不會連線到真實設備，所有位址初始為 0 / OFF）"
                : $"（模擬裝置：不會連線到真實設備，預設值 {string.Join(", ", opts.Presets)}）");
        }
        RunLogWriter? log = null;
        if (opts.Log)
        {
            try
            {
                log = RunLogWriter.Create(new RunLogSettings { Path = opts.LogPath, Trace = opts.LogTrace },
                    System.IO.Path.GetFileNameWithoutExtension(path), opts.Simulate);
            }
            catch (IOException ex)
            {
                stderr.WriteLine(ex.Message);
                return ExitUsage;
            }
            stderr.WriteLine($"（log 寫入 {log.FilePath}）");
        }
        int exit;
        using (log) exit = await Execute(path, compiled.Script!, lines, opts.Trace, factory, log);
        if (sim is not null)
            foreach (var d in sim.UnappliedPresetDevices)
                stderr.WriteLine(d is null
                    ? "（--set 沒有套用：script 沒有連線到預設裝置）"
                    : $"（--set 沒有套用：script 沒有連線到裝置 {d}）");
        return exit;
    }

    private async Task<int> Execute(string path, Language.Ast.ScriptNode script, string[] lines, bool trace, ITransportFactory factory,
        RunLogWriter? log)
    {
        using var control = new ExecutionControl();
        var interp = new Interpreter(script, factory, control);
        OnRunStarted?.Invoke(control);

        var printer = new TracePrinter(stdout, lines, trace);
        var consume = Task.Run(async () =>
        {
            await foreach (var e in interp.Events.ReadAllAsync())
            {
                printer.Print(e);
                log?.Write(e);
                // 被 try 攔截的錯誤以 warning 印到 stderr，不影響結束代碼（D-044）
                if (e is ErrorCaught c)
                    PrintDiagnostic(path, c.Error with
                    {
                        Severity = Severity.Warning,
                        Message = $"{c.Error.Message}（已被第 {c.CatchSpan.StartLine} 行的 catch 攔截，類別 {c.Kind.Keyword()}）",
                    }, lines);
            }
        });
        var result = await interp.RunAsync();
        await consume;
        stdout.Flush();

        switch (result.Status)
        {
            case FinishStatus.Completed:
                stderr.WriteLine("完成");
                break;
            case FinishStatus.Stopped:
                stderr.WriteLine("已停止");
                break;
            case FinishStatus.Failed:
                stderr.Write("失敗：");
                PrintDiagnostic(path, result.Error!, lines);
                break;
        }
        if (result.Finally is { Status: not FinallyStatus.Completed } fin)
        {
            stderr.Write(fin.Status == FinallyStatus.TimedOut ? "finally 逾時：" : "finally 失敗：");
            if (fin.Error is not null) PrintDiagnostic(path, fin.Error, lines);
            else stderr.WriteLine();
        }

        return result.Status switch
        {
            FinishStatus.Completed => ExitCompleted,
            FinishStatus.Stopped => ExitStopped,
            _ => ExitFailed,
        };
    }

    /// <summary>
    /// modscript fmt：預設把結果印到 stdout（只能一個檔）；--write 直接改檔；--check 只檢查。
    /// 結束代碼：0 成功 / 都已格式化、1 有檔案需要格式化（--check）、3 語法錯誤、4 參數或檔案錯誤。
    /// </summary>
    private async Task<int> FormatAsync(List<string> args)
    {
        bool write = args.Remove("--write");
        bool check = args.Remove("--check");
        var unknown = args.Where(a => a.StartsWith('-')).ToList();
        string? error = unknown.Count > 0 ? $"未知的選項：{string.Join(" ", unknown)}"
            : args.Count == 0 ? "缺少 script 檔路徑"
            : write && check ? "--write 與 --check 不能同時使用"
            : !write && !check && args.Count > 1 ? "輸出到 stdout 時只能指定一個檔；多個檔請用 --write 或 --check"
            : null;
        if (error is not null)
        {
            stderr.WriteLine(error);
            PrintUsage(stderr);
            return ExitUsage;
        }

        int exit = ExitCompleted;
        foreach (var path in args)
        {
            string source;
            try
            {
                // 用 GetString 而不是 ReadAllText，保留 BOM 字元，formatter 會原樣保留
                source = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                stderr.WriteLine($"無法讀取 {path}：{ex.Message}");
                return ExitUsage;
            }

            var result = ScriptFormatter.Format(source);
            if (!result.Succeeded)
            {
                var lines = source.Replace("\r\n", "\n").Split('\n');
                foreach (var d in result.Diagnostics.Where(d => d.IsError)) PrintDiagnostic(path, d, lines);
                stderr.WriteLine($"有語法錯誤，無法格式化：{path}");
                exit = ExitCheckErrors;
                continue;
            }

            var changed = result.Text != source;
            if (check)
            {
                if (changed)
                {
                    stderr.WriteLine($"需要格式化：{path}");
                    if (exit == ExitCompleted) exit = ExitFailed;
                }
            }
            else if (write)
            {
                if (changed)
                {
                    await File.WriteAllTextAsync(path, result.Text, new UTF8Encoding(false));
                    stderr.WriteLine($"已格式化：{path}");
                }
            }
            else
            {
                stdout.Write(result.Text);
            }
        }
        return exit;
    }

    private void PrintDiagnostic(string path, Diagnostic d, string[] lines)
    {
        var sev = d.Severity switch { Severity.Error => "error", Severity.Warning => "warning", _ => "info" };
        stderr.WriteLine($"{path}({d.Span.StartLine},{d.Span.StartCol}): {sev} {d.Code}: {d.Message}");
        if (d.Span.StartLine < 1 || d.Span.StartLine > lines.Length) return;
        var line = lines[d.Span.StartLine - 1].TrimEnd('\r');
        stderr.WriteLine($"    {line}");
        var start = Math.Clamp(d.Span.StartCol - 1, 0, line.Length);
        var width = d.Span.EndLine == d.Span.StartLine ? Math.Max(1, d.Span.EndCol - d.Span.StartCol) : Math.Max(1, line.Length - start);
        var pad = new string(line.Take(start).Select(c => c == '\t' ? '\t' : ' ').ToArray());
        stderr.WriteLine($"    {pad}{new string('^', Math.Min(width, Math.Max(1, line.Length - start)))}");
        // 錯誤發生在副程式內：由外到內列出呼叫那一行（D-051）
        foreach (var f in d.CallStack)
        {
            var callLine = f.CallSite.StartLine >= 1 && f.CallSite.StartLine <= lines.Length
                ? TracePrinter.StripComment(lines[f.CallSite.StartLine - 1]).Trim()
                : f.Name;
            stderr.WriteLine($"    呼叫路徑：第 {f.CallSite.StartLine} 行 {callLine}");
        }
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("""
            用法：
              modscript check <script.mbs> [--json]
                  只做 parse + 靜態檢查；--json 以 JSON 輸出診斷到 stdout
              modscript run <script.mbs> [--trace] [--sim [--set 位址=值]...] [--log | --log=路徑] [--log-trace]
                  執行；--trace 顯示行號與封包
                  --log  寫入 log 檔到執行檔目錄下的 logs\（--log=路徑 指定檔案或資料夾；--log-trace 含封包）
                  --sim  使用記憶體內的模擬裝置（不連線到真實設備）
                  --set  設定模擬裝置的初始值，可重複，例如 --set hr[10]=1234 --set di[5]=ON
                         有名稱的裝置加上前綴：--set plc.hr[0]=5
              modscript fmt <script.mbs>... [--write | --check]
                  格式化；預設輸出到 stdout（一個檔），--write 直接改檔，--check 只檢查（需要格式化時結束代碼 1）

            執行中按 Ctrl+C 停止（會執行 finally），再按一次強制結束。
            結束代碼：0 完成、1 失敗、2 已停止、3 靜態檢查錯誤、4 參數或檔案錯誤
            """);
    }
}

/// <summary>
/// 把執行事件印成 trace：
/// <code>
/// [  0.012s] L3   hr[100] = 1234
///             TX 00 01 00 00 00 06 01 06 00 64 04 D2
///             RX 00 01 00 00 00 06 01 06 00 64 04 D2  (12 ms)
/// </code>
/// 沒有 --trace 時只印 log。
/// </summary>
public sealed class TracePrinter(TextWriter output, string[] sourceLines, bool trace)
{
    private const string Indent = "            ";
    private DateTimeOffset? _start;
    private int _lastLine;
    /// <summary>每一行最近一次執行時的呼叫深度；副程式本體內的行依深度縮排（D-051）。</summary>
    private readonly Dictionary<int, int> _lineDepth = new();

    public void Print(ExecEvent e)
    {
        _start ??= e.Time;
        switch (e)
        {
            case LineEntered l when trace:
                _lineDepth[l.Span.StartLine] = l.CallStack?.Count ?? 0;
                Header(e.Time, l.Span.StartLine);
                break;
            case FrameSent f when trace:
                EnsureHeader(f.Time, f.Span.StartLine);
                output.WriteLine($"{Indent}TX {DeviceTag(f.Device)}{ModbusFrames.ToHex(f.Bytes)}");
                break;
            case FrameReceived f when trace:
                EnsureHeader(f.Time, f.Span.StartLine);
                output.WriteLine($"{Indent}RX {DeviceTag(f.Device)}{ModbusFrames.ToHex(f.Bytes)}  ({Math.Round(f.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)} ms)");
                break;
            case LineWaiting w when trace:
                EnsureHeader(w.Time, w.Span.StartLine);
                output.WriteLine($"{Indent}WAIT #{w.PollCount} {w.LastValue}"
                    + (ValueFormatter.HeldText(w) is { } held ? $"（{held}）" : ""));
                break;
            case LogEmitted log when trace:
                EnsureHeader(log.Time, log.Span.StartLine);
                output.WriteLine($"{Indent}LOG {log.Message}");
                break;
            case LogEmitted log:
                output.WriteLine(log.Message);
                break;
            case ErrorCaught c when trace:
                EnsureHeader(c.Time, c.CatchSpan.StartLine);
                output.WriteLine($"{Indent}CATCH {c.Kind.Keyword()} {c.Error.Code} {c.Error.Message}");
                break;
            case TryRetried r when trace:
                EnsureHeader(r.Time, r.TrySpan.StartLine);
                output.WriteLine($"{Indent}RETRY #{r.Attempt}");
                break;
        }
    }

    private static string DeviceTag(string? device) => RunLogFormatter.DeviceTag(device);

    private void Header(DateTimeOffset time, int line)
    {
        var indent = new string(' ', 2 * _lineDepth.GetValueOrDefault(line));
        output.WriteLine($"{Stamp(time)} {$"L{line}",-4} {indent}{SourceText(line)}");
        _lastLine = line;
    }

    /// <summary>封包屬於另一行時（例如 while 條件重新求值、else if）補印該行。</summary>
    private void EnsureHeader(DateTimeOffset time, int line)
    {
        if (line != _lastLine && line > 0) Header(time, line);
    }

    private string Stamp(DateTimeOffset t)
    {
        var s = (t - _start!.Value).TotalSeconds;
        return $"[{s.ToString("0.000", CultureInfo.InvariantCulture),7}s]";
    }

    private string SourceText(int line) =>
        line >= 1 && line <= sourceLines.Length ? StripComment(sourceLines[line - 1]).Trim() : "";

    /// <summary>去掉字串外的 // 或 # 註解。</summary>
    public static string StripComment(string line)
    {
        bool inString = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c == '#' || (c == '/' && i + 1 < line.Length && line[i + 1] == '/')) return line[..i];
        }
        return line;
    }
}
