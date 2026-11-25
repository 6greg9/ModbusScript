using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime.Tests;

internal sealed record RunOutcome(ScriptResult Result, List<ExecEvent> Events, FakeTransport Fake)
{
    public IEnumerable<string> Logs => Events.OfType<LogEmitted>().Select(l => l.Message);
}

internal static class TestHelpers
{
    public const string Connect = "connect tcp \"127.0.0.1\"\n";

    public static ScriptNode Compile(string src, bool allowWarnings = true)
    {
        var r = ScriptCompiler.Compile(src);
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        if (!allowWarnings) Assert.Empty(r.Diagnostics);
        return r.Script!;
    }

    /// <summary>解析但不做靜態檢查（測試只有執行期才會抓到的錯誤）。</summary>
    public static ScriptNode ParseOnly(string src)
    {
        var r = ScriptParser.Parse(src);
        Assert.NotNull(r.Script);
        return r.Script!;
    }

    public static Interpreter Create(ScriptNode script, FakeTransport fake, ExecutionControl? control = null, InterpreterOptions? options = null) =>
        new(script, new DelegateTransportFactory(_ => fake), control, options);

    public static async Task<RunOutcome> Run(string src, FakeTransport? fake = null, ExecutionControl? control = null,
        InterpreterOptions? options = null, bool analyze = true)
    {
        fake ??= new FakeTransport();
        var script = analyze ? Compile(src) : ParseOnly(src);
        var interp = Create(script, fake, control, options);
        var result = await interp.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return new RunOutcome(result, interp.Events.Drain(), fake);
    }

    public static string Describe(ExecEvent e) => e switch
    {
        ScriptStarted => "Started",
        LineEntered l => $"Enter L{l.Span.StartLine}" + (l.LoopIterations.Count > 0 ? $" [{string.Join(",", l.LoopIterations)}]" : ""),
        LineExited l => $"Exit L{l.Span.StartLine} {l.Result}",
        LineWaiting w => $"Wait L{w.Span.StartLine} #{w.PollCount} {w.LastValue}",
        FrameSent f => $"TX L{f.Span.StartLine}",
        FrameReceived f => $"RX L{f.Span.StartLine}",
        LogEmitted l => $"Log {l.Message}",
        Paused p => $"Paused L{p.Span.StartLine} {p.Reason}",
        ScriptFinished f => $"Finished {f.Status}",
        _ => e.GetType().Name,
    };

    public static async Task WaitUntil(Func<bool> cond, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("條件未在時間內成立");
            await Task.Delay(5);
        }
    }
}
