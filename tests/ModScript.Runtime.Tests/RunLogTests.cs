using System.Text;
using ModScript.Cli;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Runtime.Logging;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime.Tests;

/// <summary>log 寫入檔案（D-046）：格式、NLog 寫檔、分檔、清理舊檔、CLI 參數。</summary>
public class RunLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modscript-log-tests-" + Guid.NewGuid().ToString("N"));

    public RunLogTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly DateTimeOffset T = new(new DateTime(2026, 11, 25, 14, 15, 11, 237, DateTimeKind.Local));
    private static SourceSpan L(int line) => new(line, 1, line, 2);
    private static DateTimeOffset At(int ms) => T.AddMilliseconds(ms);

    // ───────────── 格式 ─────────────

    [Fact]
    public void Formatter_DefaultContent()
    {
        var f = new RunLogFormatter("showcase", simulated: true, trace: false);
        var err = new Diagnostic(Severity.Error, "MS3002", "急停未解除", L(76));
        var fail = new Diagnostic(Severity.Error, "MS3002", "設定值沒有寫進去", L(65));
        var lines = new ExecEvent[]
        {
            new ScriptStarted(T),
            new LogEmitted(At(10), L(27), "陣列 [1, 2]"),
            new FrameSent(At(11), L(28), [0x01]),                  // 預設不寫封包
            new ErrorCaught(At(20), L(78), ErrorKind.Check, err),
            new TryRetried(At(21), L(75), 1),                       // retry 只在含封包時寫
            new ScriptFinished(At(1500), FinishStatus.Failed, fail,
                new FinallyResult(FinallyStatus.Completed, null, TimeSpan.FromMilliseconds(7.2))),
        }.SelectMany(f.Format).ToList();

        Assert.Equal(new[]
        {
            "2026-11-25 14:15:11.237  INFO   開始執行 showcase（模擬裝置）",
            "2026-11-25 14:15:11.247  LOG    L27  陣列 [1, 2]",
            "2026-11-25 14:15:11.257  WARN   L76  已攔截（第 78 行的 catch，類別 check）：MS3002 急停未解除",
            "2026-11-25 14:15:12.737  ERROR  L65  失敗（1.500 s）：MS3002 設定值沒有寫進去",
            "2026-11-25 14:15:12.737  INFO   finally 完成（7 ms）",
        }, lines);
    }

    [Fact]
    public void Formatter_TraceAndOtherEndings()
    {
        var f = new RunLogFormatter("x", simulated: false, trace: true);
        Assert.Equal("2026-11-25 14:15:11.237  INFO   開始執行 x", f.Format(new ScriptStarted(T)).Single());
        Assert.EndsWith("TRACE  L3  TX 00 01 0A", f.Format(new FrameSent(T, L(3), [0x00, 0x01, 0x0A])).Single());
        Assert.EndsWith("TRACE  L3  RX 00 01  (4 ms)", f.Format(new FrameReceived(T, L(3), [0x00, 0x01], TimeSpan.FromMilliseconds(4))).Single());
        Assert.EndsWith("TRACE  L5  WAIT #3 OFF", f.Format(new LineWaiting(T, L(5), 3, "OFF")).Single());
        Assert.EndsWith("TRACE  L2  RETRY #2", f.Format(new TryRetried(T, L(2), 2)).Single());
        Assert.EndsWith("WARN   已停止（2:00:05）", f.Format(new ScriptFinished(T.AddHours(2).AddSeconds(5), FinishStatus.Stopped, null, null)).Single());

        var timeout = new Diagnostic(Severity.Error, "MS3301", "finally 超過時間上限 5s", L(9));
        var done = f.Format(new ScriptFinished(T, FinishStatus.Completed, null, new FinallyResult(FinallyStatus.TimedOut, timeout, TimeSpan.FromSeconds(5))));
        Assert.EndsWith("INFO   完成（0.000 s）", done[0]);
        Assert.EndsWith("ERROR  L9  finally 逾時：MS3301 finally 超過時間上限 5s", done[1]);
    }

    [Fact]
    public void Formatter_MultiLineMessageIsIndented()
    {
        var line = new RunLogFormatter("x", false, false).Format(new LogEmitted(T, L(4), "第一行\n第二行")).Single();
        var parts = line.Split("\r\n");
        Assert.Equal("2026-11-25 14:15:11.237  LOG    L4  第一行", parts[0]);
        Assert.Equal(new string(' ', parts[0].Length - "第一行".Length) + "第二行", parts[1]);
    }

    // ───────────── 寫檔 ─────────────

    [Fact]
    public void Writer_CreatesNamedFile_Utf8NoBom_Crlf()
    {
        var now = new DateTime(2026, 11, 25, 14, 15, 11);
        string path;
        using (var w = RunLogWriter.Create(new RunLogSettings { Path = _dir }, "my script", simulated: false, now))
        {
            path = w.FilePath;
            w.Write(new ScriptStarted(T));
            w.Write(new LogEmitted(At(5), L(2), "溫度 {25}"));   // 大括號原樣寫出（不當成 message template）
        }
        Assert.Equal(Path.Combine(_dir, "my script_20261125-141511.log"), path);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Equal("2026-11-25 14:15:11.237  INFO   開始執行 my script\r\n2026-11-25 14:15:11.242  LOG    L2  溫度 {25}\r\n", text);

        using (var again = RunLogWriter.Create(new RunLogSettings { Path = _dir }, "my script", false, now))
            Assert.Equal(Path.Combine(_dir, "my script_20261125-141511_2.log"), again.FilePath);   // 同一秒：不覆蓋
    }

    [Fact]
    public void Writer_ExplicitFile_Appends_AndInvalidNamesAreSanitized()
    {
        var file = Path.Combine(_dir, "sub", "run.log");
        File.WriteAllText(Path.Combine(_dir, "placeholder.txt"), "");
        for (int i = 0; i < 2; i++)
        {
            using var w = RunLogWriter.Create(new RunLogSettings { Path = file }, "x", false);
            Assert.Equal(file, w.FilePath);
            w.Write(new LogEmitted(T, L(1), $"第 {i} 次"));
        }
        Assert.Equal(2, File.ReadAllLines(file).Length);

        using var bad = RunLogWriter.Create(new RunLogSettings { Path = _dir }, "a/b\0c", false, new DateTime(2026, 1, 1));
        Assert.Equal("a_b_c_20260101-000000.log", Path.GetFileName(bad.FilePath));
    }

    [Fact]
    public void Writer_RollsOverAboveMaxSize_KeepingEveryLine()
    {
        string first;
        using (var w = RunLogWriter.Create(new RunLogSettings { Path = _dir, MaxFileBytes = 1000 }, "big", false, new DateTime(2026, 1, 1)))
        {
            first = w.FilePath;
            for (int i = 0; i < 100; i++) w.Write(new LogEmitted(T, L(1), $"第 {i:000} 筆，補一些長度讓檔案變大"));
        }
        var files = Directory.GetFiles(_dir, "big_20260101-000000*.log");
        Assert.True(files.Length > 1, $"沒有分檔：{string.Join(", ", files.Select(Path.GetFileName))}");
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= 1200, $"{Path.GetFileName(f)} 太大"));
        // NLog 分出來的檔名也要符合清理舊檔的規則，否則永遠不會被刪
        Assert.All(files, f => Assert.Matches(@"^big_20260101-000000(_\d+)*\.log$", Path.GetFileName(f)));
        var all = files.SelectMany(File.ReadAllLines).ToList();
        Assert.Equal(100, all.Count);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"第 {i:000} 筆"), all.Select(l => l[(l.IndexOf("L1  ") + 4)..][..7]).Order());
        Assert.Contains(first, files);

        foreach (var f in files) File.SetLastWriteTime(f, new DateTime(2025, 1, 1));
        RunLogWriter.DeleteExpired(_dir, TimeSpan.FromDays(30), new DateTime(2026, 1, 1));
        Assert.Empty(Directory.GetFiles(_dir, "big_*.log"));
    }

    [Fact]
    public void DeleteExpired_OnlyOldModScriptLogs()
    {
        var now = new DateTime(2026, 11, 25, 12, 0, 0);
        string Make(string name, int daysOld)
        {
            var p = Path.Combine(_dir, name);
            File.WriteAllText(p, "x");
            File.SetLastWriteTime(p, now.AddDays(-daysOld));
            return p;
        }
        var oldOwn = Make("monitor_20261001-080000.log", 40);
        var oldRolled = Make("monitor_20261001-080000_01.log", 40);
        var recent = Make("monitor_20261120-080000.log", 5);
        var foreign = Make("notes.log", 40);
        var other = Make("data_20261001-080000.txt", 40);

        RunLogWriter.DeleteExpired(_dir, TimeSpan.FromDays(30), now);
        Assert.False(File.Exists(oldOwn));
        Assert.False(File.Exists(oldRolled));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreign));     // 不是 ModScript 的檔名，不動
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Writer_UnwritablePath_ThrowsIOExceptionWithPath()
    {
        var blocker = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocker, "");
        var ex = Assert.Throws<IOException>(() => RunLogWriter.Create(new RunLogSettings { Path = Path.Combine(blocker, "logs") }, "x", false));
        Assert.Contains("a-file", ex.Message);
    }

    // ───────────── CLI ─────────────

    private async Task<(int code, string stdout, string stderr, FakeTransport fake)> Cli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var fake = new FakeTransport();
        var app = new CliApp(o, e) { TransportFactory = new DelegateTransportFactory(_ => fake) };
        var code = await app.RunAsync(args).WaitAsync(TimeSpan.FromSeconds(30));
        return (code, o.ToString(), e.ToString(), fake);
    }

    private string Script(string src)
    {
        var p = Path.Combine(_dir, "t.mbs");
        File.WriteAllText(p, src);
        return p;
    }

    [Fact]
    public async Task Cli_LogToFolder_AndTrace()
    {
        var script = Script("connect tcp \"h\"\nhr[0] = 1\nlog \"hr0 = {hr[0]}\"\n");
        var logs = Path.Combine(_dir, "logs");
        var (code, stdout, stderr, _) = await Cli("run", script, $"--log={logs}");
        Assert.Equal(0, code);
        Assert.Equal("hr0 = 1", stdout.Trim());                 // stdout 不受影響
        var file = Assert.Single(Directory.GetFiles(logs, "t_*.log"));
        Assert.Contains($"（log 寫入 {file}）", stderr);
        var text = File.ReadAllText(file);
        Assert.Contains("LOG    L3  hr0 = 1", text);
        Assert.Contains("INFO   完成", text);
        Assert.DoesNotContain("TX ", text);

        var traced = Path.Combine(_dir, "traced.log");
        (code, _, _, _) = await Cli("run", script, $"--log={traced}", "--log-trace");
        Assert.Equal(0, code);
        Assert.Contains("TRACE  L2  TX ", File.ReadAllText(traced));
    }

    [Fact]
    public async Task Cli_LogErrors_ExitCode4()
    {
        var script = Script("connect tcp \"h\"\nhr[0] = 1\n");
        var blocker = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocker, "");
        var (code, _, stderr, fake) = await Cli("run", script, $"--log={Path.Combine(blocker, "logs")}");
        Assert.Equal(4, code);
        Assert.Contains("無法寫入 log", stderr);
        Assert.Empty(fake.Calls);                                // 沒有執行

        (code, _, stderr, _) = await Cli("check", script, "--log");
        Assert.Equal(4, code);
        (code, _, stderr, _) = await Cli("run", script, "--log=");
        Assert.Equal(4, code);
    }
}
