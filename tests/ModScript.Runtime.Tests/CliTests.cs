using System.Text.RegularExpressions;
using ModScript.Cli;
using ModScript.Runtime;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime.Tests;

public class CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modscript-tests-" + Guid.NewGuid().ToString("N"));

    public CliTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string WriteScript(string src, string name = "t.mbs")
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, src);
        return p;
    }

    private static async Task<(int code, string stdout, string stderr)> Cli(string[] args, FakeTransport? fake = null,
        Action<ExecutionControl>? onStart = null, ITransportFactory? factory = null)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        fake ??= new FakeTransport();
        var app = new CliApp(o, e)
        {
            TransportFactory = factory ?? new DelegateTransportFactory(_ => fake),
            OnRunStarted = onStart,
        };
        var code = await app.RunAsync(args).WaitAsync(TimeSpan.FromSeconds(30));
        return (code, o.ToString().Replace("\r\n", "\n"), e.ToString().Replace("\r\n", "\n"));
    }

    internal static string Normalize(string trace) =>
        Regex.Replace(Regex.Replace(trace, @"\[\s*\d+\.\d{3}s\]", "[t]"), @"\(\d+ ms\)", "(n ms)");

    [Fact]
    public async Task Trace_Format_MatchesSpec()
    {
        var p = WriteScript("connect tcp \"127.0.0.1\"\n\nhr[100] = 1234\n");
        var (code, stdout, _) = await Cli(["run", p, "--trace"]);
        Assert.Equal(0, code);
        var lines = stdout.Split('\n');
        Assert.Matches(@"^\[  0\.\d{3}s\] L1   connect tcp ""127\.0\.0\.1""$", lines[0]);
        Assert.Matches(@"^\[  0\.\d{3}s\] L3   hr\[100\] = 1234$", lines[1]);
        Assert.Equal("            TX 00 01 00 00 00 06 01 06 00 64 04 D2", lines[2]);
        Assert.Matches(@"^            RX 00 01 00 00 00 06 01 06 00 64 04 D2  \(\d+ ms\)$", lines[3]);
    }

    [Fact]
    public async Task Run_WithoutTrace_PrintsOnlyLogs()
    {
        var p = WriteScript("connect tcp \"h\"\nhr[0] = 5\nlog \"v = {hr[0]}\"");
        var (code, stdout, stderr) = await Cli(["run", p]);
        Assert.Equal((0, "v = 5\n"), (code, stdout));
        Assert.Contains("完成", stderr);
    }

    [Fact]
    public async Task Exit1_OnFailure_WithLocation()
    {
        var p = WriteScript("connect tcp \"h\"\nexpect di[5] == ON else fail \"門沒關\"");
        var (code, _, stderr) = await Cli(["run", p]);
        Assert.Equal(1, code);
        Assert.Contains("(2,1): error MS3002: 門沒關", stderr);
        Assert.Contains("    expect di[5] == ON", stderr);
    }

    [Fact]
    public async Task Exit2_OnStop_RunsFinally()
    {
        var fake = new FakeTransport();
        var p = WriteScript("connect tcp \"h\"\ncoil[0] = ON\nloop {\n  delay 1s\n}\nfinally {\n  coil[0] = OFF\n}");
        var (code, _, stderr) = await Cli(["run", p], fake, c => _ = Task.Run(async () =>
        {
            await TestHelpers.WaitUntil(() => fake.Coils[0]);
            c.Stop();
        }));
        Assert.Equal(2, code);
        Assert.False(fake.Coils[0]);
        Assert.Contains("已停止", stderr);
    }

    [Fact]
    public async Task Exit3_OnCheckErrors_RunDoesNotExecute()
    {
        var fake = new FakeTransport();
        var p = WriteScript("connect tcp \"h\"\nir[0] = 1");
        var (code, _, stderr) = await Cli(["run", p], fake);
        Assert.Equal(3, code);
        Assert.Contains("error MS1102", stderr);
        Assert.Equal(0, fake.ConnectCount);
        var (code2, _, _) = await Cli(["check", p]);
        Assert.Equal(3, code2);
    }

    [Fact]
    public async Task Check_Ok_And_Warnings()
    {
        var (code, stdout, _) = await Cli(["check", WriteScript("log \"hi\"")]);
        Assert.Equal((0, "檢查通過\n"), (code, stdout));
        var (code2, stdout2, stderr2) = await Cli(["check", WriteScript("let unused = 1")]);
        Assert.Equal(0, code2);
        Assert.Contains("1 個警告", stdout2);
        Assert.Contains("warning MS2003", stderr2);
    }

    [Fact]
    public async Task Syntax_Error_ShowsCaret()
    {
        var (code, _, stderr) = await Cli(["check", WriteScript("let a = 1\n  wiat hr[0] == 1\n")]);
        Assert.Equal(3, code);
        Assert.Contains("(2,3): error MS1001", stderr);
        Assert.Contains("\n      ^^^^\n", stderr);
    }

    [Theory]
    [InlineData]
    [InlineData("frobnicate", "x.mbs")]
    [InlineData("run")]
    [InlineData("run", "a.mbs", "--nope")]
    [InlineData("check", "a.mbs", "--trace")]
    public async Task Exit4_OnUsageErrors(params string[] args)
    {
        var (code, _, _) = await Cli(args);
        Assert.Equal(4, code);
    }

    [Fact]
    public async Task Exit4_OnMissingFile()
    {
        var (code, _, stderr) = await Cli(["run", Path.Combine(_dir, "nope.mbs")]);
        Assert.Equal(4, code);
        Assert.Contains("無法讀取", stderr);
    }

    [Fact]
    public async Task Finally_Failure_IsReportedSeparately()
    {
        var fake = new FakeTransport();
        fake.InjectException(ModbusFunctionCodes.WriteSingleCoil, 0, 2);
        var (code, _, stderr) = await Cli(["run", WriteScript("connect tcp \"h\"\nlog \"x\"\nfinally {\n  coil[0] = OFF\n}")], fake);
        Assert.Equal(0, code);
        Assert.Contains("finally 失敗：", stderr);
        Assert.Contains("(4,3): error MS3101", stderr);
    }

    [Fact]
    public async Task Run_AgainstRealTcpSlave_WithNModbus()
    {
        await using var slave = new TcpSlave();
        slave.Store.InputRegisters.WritePoints(3, [4321]);
        var p = WriteScript($$"""
            connect tcp "127.0.0.1:{{slave.Port}}" timeout 1s
            hr[7] = 99
            log "ir[3] = {ir[3]}, hr[7] = {hr[7]}"
            """);
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await new CliApp(o, e).RunAsync(["run", p, "--trace"]).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(code == 0, e.ToString());
        var trace = Normalize(o.ToString().Replace("\r\n", "\n"));
        Assert.Contains("[t] L2   hr[7] = 99\n            TX 00 01 00 00 00 06 01 06 00 07 00 63\n            RX 00 01 00 00 00 06 01 06 00 07 00 63  (n ms)\n", trace);
        Assert.Contains("LOG ir[3] = 4321, hr[7] = 99", trace);
        Assert.Equal(99, slave.Store.HoldingRegisters.ReadPoints(7, 1)[0]);
    }

    [Fact]
    public async Task CheckJson_ReportsDiagnostics()
    {
        var p = WriteScript("connect tcp \"h\"\ndelay 5\nlet unused = 1");
        var (code, stdout, stderr) = await Cli(["check", p, "--json"]);
        Assert.Equal(3, code);
        Assert.Equal("", stderr);
        using var doc = System.Text.Json.JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(1, root.GetProperty("errors").GetInt32());
        Assert.Equal(1, root.GetProperty("warnings").GetInt32());
        var first = root.GetProperty("diagnostics")[0];
        Assert.Equal(("error", "MS1109", 2, 7), (first.GetProperty("severity").GetString(), first.GetProperty("code").GetString(),
            first.GetProperty("line").GetInt32(), first.GetProperty("column").GetInt32()));
        Assert.Contains("delay 必須是時間", first.GetProperty("message").GetString());   // 中文不跳脫

        var (okCode, okOut, _) = await Cli(["check", WriteScript("log \"hi\"", "ok.mbs"), "--json"]);
        Assert.Equal(0, okCode);
        Assert.Contains("\"ok\":true", okOut);
    }

    [Fact]
    public async Task RunSim_MultiDevice_PresetsTraceAndUnappliedWarning()
    {
        var p = WriteScript("""
            connect tcp "10.0.0.1" as plc
            connect rtu "COM3" unit 3 as meter
            connect rtu "COM3" unit 4 as inverter
            plc.hr[1] = meter.ir[1] + inverter.ir[1] + plc.hr[0]
            log "{plc.hr[1]}"
            """);
        var (code, stdout, stderr) = await Cli(["run", p, "--trace", "--sim",
            "--set", "plc.hr[0]=5", "--set", "meter.ir[1]=7", "--set", "ghost.hr[0]=1"]);
        Assert.True(code == 0, stderr);
        Assert.Contains("LOG 12", stdout);                         // inverter.ir[1] 是另一個 unit，仍為 0
        Assert.Contains("TX [plc] ", stdout);
        Assert.Contains("RX [meter] ", stdout);
        Assert.Contains("預設值 plc.hr[0]=5, meter.ir[1]=7, ghost.hr[0]=1", stderr);
        Assert.Contains("（--set 沒有套用：script 沒有連線到裝置 ghost）", stderr);
    }

    [Theory]
    [InlineData("plc.hr[3]=1", "plc", "plc.hr[3]=1")]
    [InlineData("coil[0]=ON", null, "coil[0]=ON")]
    [InlineData("_m2.coil[0]=1", "_m2", "_m2.coil[0]=ON")]
    public void SimPreset_DevicePrefix(string text, string? device, string shown)
    {
        Assert.True(SimPreset.TryParse(text, out var p, out var err), err);
        Assert.Equal((device, shown), (p.Device, p.ToString()));
    }

    [Theory]
    [InlineData("2plc.hr[0]=1")]
    [InlineData("plc..hr[0]=1")]
    [InlineData("plc.foo[0]=1")]
    public void SimPreset_InvalidDevicePrefix(string text) => Assert.False(SimPreset.TryParse(text, out _, out _));

    [Fact]
    public async Task RunSim_UsesSimulatedDevice_WithPresets()
    {
        var real = new FakeTransport { ConnectFailure = new IOException("不應該連線到真實裝置") };
        var p = WriteScript("""
            connect tcp "192.168.1.10:502"
            expect di[5] == ON else fail "門沒關"
            log "hr[10]={hr[10]} hr[11]={hr[11]:i16} coil[0]={coil[0]}"
            hr[20] = 7
            log "hr[20]={hr[20]}"
            """);
        var (code, stdout, stderr) = await Cli(["run", p, "--sim", "--set", "di[5]=ON", "--set", "hr[10]=0x00FF", "--set", "hr[11]=-2", "--set", "coil[0]=1"], real);
        Assert.True(code == 0, stderr);
        Assert.Equal("hr[10]=255 hr[11]=-2 coil[0]=ON\nhr[20]=7\n", stdout);
        Assert.Contains("模擬裝置", stderr);
        Assert.Equal(0, real.ConnectCount);

        var (failCode, _, failErr) = await Cli(["run", p, "--sim"], real);
        Assert.Equal(1, failCode);
        Assert.Contains("MS3002: 門沒關", failErr);
    }

    [Theory]
    [InlineData("run", "a.mbs", "--set", "hr[1]=2")]            // --set 需要 --sim
    [InlineData("run", "a.mbs", "--sim", "--set", "hr[1]")]      // 格式錯誤
    [InlineData("run", "a.mbs", "--sim", "--set", "hr[1]=70000")]
    [InlineData("run", "a.mbs", "--sim", "--set", "coil[1]=5")]
    [InlineData("run", "a.mbs", "--sim", "--set")]
    [InlineData("run", "a.mbs", "--json")]
    [InlineData("check", "a.mbs", "--sim")]
    [InlineData("run", "a.mbs", "b.mbs")]
    public async Task Exit4_OnBadOptions(params string[] args)
    {
        var (code, _, stderr) = await Cli(args);
        Assert.Equal(4, code);
        Assert.Contains("用法", stderr);
    }

    [Fact]
    public async Task Fmt_PrintsToStdout_WithoutTouchingFile()
    {
        var p = WriteScript("connect tcp \"h\"\nhr[0]=1+2   // x\nif hr[0]>1{\nlog \"a\"\n}");
        var before = File.ReadAllText(p);
        var (code, stdout, _) = await Cli(["fmt", p]);
        Assert.Equal(0, code);
        Assert.Equal("connect tcp \"h\"\nhr[0] = 1 + 2  // x\nif hr[0] > 1 {\n    log \"a\"\n}\n", stdout);   // 原欄位放不下 → 2 格
        Assert.Equal(before, File.ReadAllText(p));
    }

    [Fact]
    public async Task Fmt_Write_And_Check()
    {
        var messy = WriteScript("let a=1\nlog \"{a}\"", "messy.mbs");
        var clean = WriteScript("let a = 1\nlog \"{a}\"\n", "clean.mbs");

        var (checkCode, _, checkErr) = await Cli(["fmt", messy, clean, "--check"]);
        Assert.Equal(1, checkCode);
        Assert.Contains("需要格式化：" + messy, checkErr);
        Assert.DoesNotContain(clean, checkErr);

        var (writeCode, _, writeErr) = await Cli(["fmt", messy, clean, "--write"]);
        Assert.Equal(0, writeCode);
        Assert.Contains("已格式化：" + messy, writeErr);
        Assert.Equal("let a = 1\nlog \"{a}\"\n", File.ReadAllText(messy));
        Assert.Equal(0, File.ReadAllBytes(messy).Take(3).Count(b => b == 0xEF));   // 沒有加 BOM

        var (again, _, _) = await Cli(["fmt", messy, clean, "--check"]);
        Assert.Equal(0, again);
    }

    [Fact]
    public async Task Fmt_SyntaxError_Exit3_FileUnchanged()
    {
        var p = WriteScript("loop { delay 1s }\nlet a=1");
        var (code, stdout, stderr) = await Cli(["fmt", p, "--write"]);
        Assert.Equal(3, code);
        Assert.Equal("", stdout);
        Assert.Contains("error MS1001", stderr);
        Assert.Contains("無法格式化", stderr);
        Assert.Equal("loop { delay 1s }\nlet a=1", File.ReadAllText(p));
    }

    [Theory]
    [InlineData("fmt")]
    [InlineData("fmt", "a.mbs", "b.mbs")]
    [InlineData("fmt", "a.mbs", "--write", "--check")]
    [InlineData("fmt", "a.mbs", "--nope")]
    public async Task Fmt_BadOptions_Exit4(params string[] args)
    {
        var (code, _, _) = await Cli(args);
        Assert.Equal(4, code);
    }

    [Fact]
    public void StripComment_IgnoresMarkersInStrings()
    {
        Assert.Equal("log \"a // b # c\" ", TracePrinter.StripComment("log \"a // b # c\" // real"));
        Assert.Equal("hr[0] = 1 ", TracePrinter.StripComment("hr[0] = 1 # x"));
        Assert.Equal("log \"q\\\"//\"", TracePrinter.StripComment("log \"q\\\"//\""));
    }

    // ───────────── examples golden test ─────────────

    public static IEnumerable<object[]> GoldenExamples() =>
        Directory.GetFiles(Path.Combine(ExamplesDir(), "expected"), "*.trace")
            .Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(GoldenExamples))]
    public async Task Examples_Golden(string name)
    {
        var script = Path.Combine(ExamplesDir(), name + ".mbs");
        var expected = File.ReadAllText(Path.Combine(ExamplesDir(), "expected", name + ".trace")).Replace("\r\n", "\n");
        // 每個端點各自一個模擬連線（多台裝置的範例需要；單一裝置時和一個 FakeTransport 相同）
        var (code, stdout, stderr) = await Cli(["run", script, "--trace"], factory: new SimulatedNetwork());
        var actual = Normalize(stdout) + $"exit {code}\n";
        if (Environment.GetEnvironmentVariable("MODSCRIPT_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(ExamplesDir(), "expected", name + ".trace"), actual);
            return;
        }
        Assert.True(expected == actual, $"golden 不符（設定 MODSCRIPT_UPDATE_GOLDEN=1 可更新）\nstderr:\n{stderr}\nactual:\n{actual}");
    }

    private static string ExamplesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "examples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "examples");
    }
}
