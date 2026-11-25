using ModScript.Language;

namespace ModScript.Language.Tests;

public class AnalyzerTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static IReadOnlyList<Diagnostic> Analyze(string src)
    {
        var r = ScriptParser.Parse(src);
        Assert.True(r.Script is not null, "parse 失敗：" + string.Join("\n", r.Diagnostics));
        return Analyzer.Analyze(r.Script!);
    }

    private static Diagnostic Triggers(string code, string src)
    {
        var d = Analyze(src);
        return Assert.Single(d, x => x.Code == code);
    }

    private static void DoesNotTrigger(string code, string src)
    {
        var d = Analyze(src);
        Assert.DoesNotContain(d, x => x.Code == code);
    }

    [Fact]
    public void SpecExample_HasNoErrors()
    {
        var d = Analyze(File.ReadAllText(Path.Combine(ParserTests.ExamplesDir, "spec_example.mbs")));
        Assert.Empty(d);
    }

    [Fact]
    public void AllExamples_PassCheck()
    {
        foreach (var f in Directory.GetFiles(ParserTests.ExamplesDir, "*.mbs"))
        {
            var r = ScriptCompiler.Compile(File.ReadAllText(f));
            Assert.False(r.HasErrors, $"{Path.GetFileName(f)}:\n" + string.Join("\n", r.Diagnostics));
        }
    }

    // MS1101
    [Fact] public void MS1101_Undeclared() => Assert.Equal(2, Triggers("MS1101", C + "hr[0] = x").Span.StartLine);
    [Fact] public void MS1101_Declared() => DoesNotTrigger("MS1101", C + "let x = 1\nhr[0] = x");
    [Fact] public void MS1101_OutOfBlockScope() => Triggers("MS1101", C + "if true {\n  let y = 1\n  log \"{y}\"\n}\nhr[0] = y");
    [Fact] public void MS1101_InInterpolation() => Triggers("MS1101", "log \"{nope}\"");
    [Fact] public void MS1101_RepeatIndex() => DoesNotTrigger("MS1101", C + "repeat 3 as i {\n  hr[i] = i\n}");

    // MS1102
    [Fact] public void MS1102_WriteIr() => Triggers("MS1102", C + "ir[0] = 1");
    [Fact] public void MS1102_WriteDi() => Triggers("MS1102", C + "di[0] = ON");
    [Fact] public void MS1102_WriteHr() => DoesNotTrigger("MS1102", C + "hr[0] = 1\ncoil[0] = ON");

    // MS1103
    [Fact] public void MS1103_CoilBit() => Triggers("MS1103", C + "let a = coil[0].1");
    [Fact] public void MS1103_DiType() => Triggers("MS1103", C + "let a = di[0]:u16");
    [Fact] public void MS1103_HrModifiers() => DoesNotTrigger("MS1103", C + "let a = hr[0].1\nlet b = ir[0]:f32\nlog \"{a}{b}\"");

    // MS1104
    [Fact] public void MS1104_Bit16() => Triggers("MS1104", C + "let a = hr[0].16\nlog \"{a}\"");
    [Fact] public void MS1104_Bit15() => DoesNotTrigger("MS1104", C + "let a = hr[0].15\nlog \"{a}\"");

    // MS1105
    [Fact] public void MS1105_Reversed() => Triggers("MS1105", C + "let a = hr[5..3]\nlog \"{a}\"");
    [Fact] public void MS1105_ReadTooMany() => Triggers("MS1105", C + "let a = hr[0..125]\nlog \"{a}\"");
    [Fact] public void MS1105_ReadMaxOk() => DoesNotTrigger("MS1105", C + "let a = hr[0..124]\nlet b = coil[0..1999]\nlog \"{a}{b}\"");
    [Fact] public void MS1105_WriteRegsTooMany() => Triggers("MS1105", C + "let v = hr[0..123]\nhr[0..123] = v");
    [Fact] public void MS1105_WriteCoilsTooMany() => Triggers("MS1105", C + "let v = coil[0..1968]\ncoil[0..1968] = v");
    [Fact] public void MS1105_ReadCoilsTooMany() => Triggers("MS1105", C + "let a = coil[0..2000]\nlog \"{a}\"");
    [Fact] public void MS1105_AddressTooLarge() => Triggers("MS1105", C + "hr[65536] = 1");
    [Fact] public void MS1105_OneBasedZero() => Triggers("MS1105", C + "option addressing = one_based\nhr[0] = 1");
    [Fact] public void MS1105_OneBasedOne() => DoesNotTrigger("MS1105", C + "option addressing = one_based\nhr[1] = 1");

    // MS1106
    [Fact] public void MS1106_NotMultiple() => Triggers("MS1106", C + "let a = hr[0..2]:f32\nlog \"{a}\"");
    [Fact] public void MS1106_Multiple() => DoesNotTrigger("MS1106", C + "let a = hr[0..3]:f32\nlet b = hr[0..7]:f64\nlog \"{a}{b}\"");

    // MS1107
    [Fact] public void MS1107_BreakOutside() => Triggers("MS1107", C + "if true {\n  break\n}");
    [Fact] public void MS1107_BreakInsideLoop() => DoesNotTrigger("MS1107", C + "loop {\n  if hr[0] == 1 {\n    break\n  }\n}");

    // MS1108
    [Fact] public void MS1108_ReadBeforeConnect() => Triggers("MS1108", "let a = hr[0]\n" + C + "log \"{a}\"");
    [Fact] public void MS1108_FinallyWithoutConnect() => Triggers("MS1108", "log \"x\"\nfinally {\n  coil[0] = OFF\n}");
    [Fact] public void MS1108_AfterConnect() => DoesNotTrigger("MS1108", C + "let a = hr[0]\nlog \"{a}\"");

    // MS1109
    [Fact] public void MS1109_DelayInt() => Triggers("MS1109", "delay 500");
    [Fact] public void MS1109_WaitEvery() => Triggers("MS1109", C + "wait hr[0] == 1 every 100");
    [Fact] public void MS1109_WhileTimeout() => Triggers("MS1109", C + "while hr[0] == 1 timeout 5 {\n  delay 1s\n}");
    [Fact] public void MS1109_ConnectTimeout() => Triggers("MS1109", "connect tcp \"h\" timeout 3");
    [Fact] public void MS1109_VarTyped() => Triggers("MS1109", "let t = 5\ndelay t");
    [Fact] public void MS1109_Durations() => DoesNotTrigger("MS1109", C + "let t = 5s\ndelay t * 2\ndelay 100ms + 1s\nwait hr[0] == 1 every 50ms timeout 1m");
    [Fact] public void MS1109_UnknownVar_NoError() => DoesNotTrigger("MS1109", C + "let t = hr[0]\nlet d = 1s\nlet d = t\ndelay d");

    // MS1110
    [Fact] public void MS1110_UnknownKey() => Triggers("MS1110", "option speed = ABCD");
    [Fact] public void MS1110_BadValue() => Triggers("MS1110", "option byteorder = ABDC");
    [Fact] public void MS1110_WaitEveryNotDuration() => Triggers("MS1110", "option wait_every = 100");
    [Fact] public void MS1110_Valid() => DoesNotTrigger("MS1110", "option byteorder = DCBA\noption addressing = zero_based\noption write_mode = fc16\noption wait_every = 20ms");

    // MS1111
    [Fact] public void MS1111_LoopInFinally() => Triggers("MS1111", C + "log \"a\"\nfinally {\n  loop {\n    delay 1s\n  }\n}");
    [Fact] public void MS1111_WhileInFinally() => Triggers("MS1111", C + "log \"a\"\nfinally {\n  while hr[0] == 0 {\n    delay 1s\n  }\n}");
    [Fact] public void MS1111_WaitNoTimeoutInFinally() => Triggers("MS1111", C + "log \"a\"\nfinally {\n  wait hr[0] == 0\n}");
    [Fact] public void MS1111_Allowed() => DoesNotTrigger("MS1111", C + "log \"a\"\nfinally {\n  wait hr[0] == 0 timeout 1s\n  repeat 2 {\n    coil[0] = OFF\n  }\n}");

    // MS1112 / MS1113（擴充代碼，見 docs/decisions.md）
    [Fact] public void MS1112_TcpBaud() => Triggers("MS1112", "connect tcp \"h\" baud 9600");
    [Fact] public void MS1112_BadParity() => Triggers("MS1112", "connect rtu \"COM1\" parity X");
    [Fact] public void MS1112_BadPort() => Triggers("MS1112", "connect tcp \"h:99999\"");
    [Fact] public void MS1112_Valid() => DoesNotTrigger("MS1112", "connect rtu \"COM1\" baud 19200 parity E stopbits 2 unit 3 timeout 500ms");
    [Fact] public void MS1113_BitWithType() => Triggers("MS1113", C + "let a = hr[0].1:f32\nlog \"{a}\"");
    [Fact] public void MS1113_BitWithRange() => Triggers("MS1113", C + "let a = hr[0..1].1\nlog \"{a}\"");
    [Fact] public void MS1113_Plain() => DoesNotTrigger("MS1113", C + "let a = hr[0].1\nlog \"{a}\"");

    // MS2001
    [Fact]
    public void MS2001_WhileTrue()
    {
        var d = Triggers("MS2001", C + "while true {\n  delay 1s\n}");
        Assert.Equal(Severity.Warning, d.Severity);
    }
    [Fact] public void MS2001_WhileConstNonZero() => Triggers("MS2001", C + "while 1 == 1 {\n  delay 1s\n}");
    [Fact] public void MS2001_WhileCondition() => DoesNotTrigger("MS2001", C + "while hr[0] == 1 {\n  delay 1s\n}");

    // MS2002
    [Fact] public void MS2002_LoopNoBlocking() => Triggers("MS2002", C + "let a = 0\nloop {\n  let a = a + 1\n  log \"{a}\"\n}");
    [Fact] public void MS2002_RepeatNoBlocking() => Triggers("MS2002", "let a = 0\nrepeat 3 {\n  let a = a + 1\n}\nlog \"{a}\"");
    [Fact] public void MS2002_WhileNoBlocking() => Triggers("MS2002", "let a = 0\nwhile a < 3 {\n  let a = a + 1\n}");
    [Fact] public void MS2002_LoopWithDelay() => DoesNotTrigger("MS2002", C + "loop {\n  delay 1s\n}");
    [Fact] public void MS2002_ReadInNestedIf() => DoesNotTrigger("MS2002", C + "loop {\n  if hr[0] == 1 {\n    break\n  }\n}");
    [Fact] public void MS2002_WhileConditionReads() => DoesNotTrigger("MS2002", C + "let n = 0\nwhile hr[0] == 0 {\n  let n = n + 1\n}\nlog \"{n}\"");

    // MS2003
    [Fact]
    public void MS2003_Unused()
    {
        var d = Triggers("MS2003", "let a = 1");
        Assert.Equal(Severity.Warning, d.Severity);
    }
    [Fact] public void MS2003_UnusedRepeatIndex() => Triggers("MS2003", C + "repeat 2 as i {\n  delay 1ms\n}");
    [Fact] public void MS2003_Used() => DoesNotTrigger("MS2003", "let a = 1\nlog \"{a}\"");

    [Fact]
    public void Compile_CombinesParseAndAnalyze()
    {
        var r = ScriptCompiler.Compile("delay 5");
        Assert.True(r.HasErrors);
        Assert.Equal("MS1109", r.Diagnostics[0].Code);
    }
}
