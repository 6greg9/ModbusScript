using System.Text.RegularExpressions;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Language.Completion;
using ModScript.Language.Grammar;

namespace ModScript.Language.Tests;

/// <summary>編輯器自動完成的情境判斷（D-045）。▌ 標示游標位置。</summary>
public class CompletionTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static CompletionResult? At(string src)
    {
        var offset = src.IndexOf('▌');
        Assert.True(offset >= 0, "測試原始碼要用 ▌ 標示游標");
        return ScriptCompletion.Complete(src.Remove(offset, 1), offset);
    }

    private static List<string> Texts(string src) => At(src)?.Items.Select(i => i.Text).ToList() ?? [];

    private static readonly string[] Values = ["coil", "di", "hr", "ir", "ON", "OFF", "true", "false", "elapsed", "not"];

    // ───────────── 行首 ─────────────

    [Fact]
    public void StatementStart_TopLevel()
    {
        var t = Texts(C + "▌");
        Assert.Equal(new[] { "connect", "unit", "option", "let", "wait", "delay", "expect", "fail", "log", "if", "repeat",
            "while", "loop", "try", "const", "sub", "finally", "coil", "hr" }, t);
    }

    [Theory]
    [InlineData("loop {\n    ▌", "break", true)]
    [InlineData("loop {\n    if true {\n        ▌", "break", true)]
    [InlineData("loop {\n    log \"a\"\n}\n▌", "break", false)]                       // 已離開迴圈
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    ▌", "retry", true)]
    [InlineData("try {\n    ▌", "retry", false)]                                       // try 區塊內不是 catch
    [InlineData("try {\n    hr[0] = 1\n} catch {\n    log \"a\"\n}\n▌", "retry", false)]
    [InlineData("if true {\n    ▌", "finally", false)]                                 // 只能在最外層
    [InlineData("▌\nfinally {\n    coil[0] = OFF\n}", "finally", false)]                // 檔案中已經有 finally
    [InlineData("log \"a\"\nfinally {\n    ▌", "loop", false)]                         // MS1111
    [InlineData("log \"a\"\nfinally {\n    ▌", "while", false)]
    [InlineData("log \"a\"\nfinally {\n    try {\n        coil[0] = OFF\n    } catch {\n        ▌", "retry", false)]
    [InlineData("log \"a\"\nfinally {\n    ▌", "try", true)]
    public void StatementStart_DependsOnBlock(string body, string word, bool expected) =>
        Assert.Equal(expected, Texts(C + body).Contains(word));

    [Fact]
    public void StatementStart_OnlyWritableSpaces() =>
        Assert.DoesNotContain(Texts(C + "▌"), t => t is "di" or "ir");

    // ───────────── } 之後 ─────────────

    [Theory]
    [InlineData("if true {\n    log \"a\"\n} ▌", new[] { "else" })]
    [InlineData("if true {\n    log \"a\"\n} else if false {\n    log \"b\"\n} ▌", new[] { "else" })]
    [InlineData("try {\n    hr[0] = 1\n} ▌", new[] { "catch" })]
    [InlineData("try {\n    hr[0] = 1\n} catch comm {\n    log \"a\"\n} ▌", new[] { "catch" })]
    [InlineData("loop {\n    break\n} ▌", new string[0])]
    [InlineData("if true {\n    log \"a\"\n} else ▌", new[] { "if" })]
    public void AfterCloseBrace(string body, string[] expected) => Assert.Equal(expected, Texts(C + body));

    // ───────────── catch 類別 ─────────────

    [Fact]
    public void CatchKinds_AllThenExcludeUsed()
    {
        var r = At(C + "try {\n    hr[0] = 1\n} catch ▌")!;
        Assert.Equal(new[] { "fail", "check", "modbus", "comm", "script", "internal" }, r.Items.Select(i => i.Text));
        Assert.True(r.TriggerOnEmptyPrefix);
        Assert.All(r.Items, i => Assert.Equal(CompletionKind.ErrorKind, i.Kind));
        Assert.Contains("MS3102–MS3104", r.Items.Single(i => i.Text == "comm").Description);

        Assert.DoesNotContain("comm", Texts(C + "try {\n    hr[0] = 1\n} catch comm, ▌"));
        var later = Texts(C + "try {\n    hr[0] = 1\n} catch comm {\n    log \"a\"\n} catch check, fail {\n    log \"b\"\n} catch ▌");
        Assert.Equal(new[] { "modbus", "script", "internal" }, later);
    }

    [Fact]
    public void CatchKinds_NestedTryIsIndependent()
    {
        var src = C + "try {\n    try {\n        hr[0] = 1\n    } catch comm {\n        log \"a\"\n    }\n} catch ▌";
        Assert.Contains("comm", Texts(src));
        Assert.Empty(Texts(C + "try {\n    hr[0] = 1\n} catch comm ▌"));   // 類別後面要接 , 或 {
    }

    // ───────────── connect / option / 型別 ─────────────

    [Theory]
    [InlineData("connect ▌", new[] { "tcp", "rtu" })]
    [InlineData("connect tcp \"h\" ▌", new[] { "unit", "timeout", "as" })]
    [InlineData("connect rtu \"COM3\" ▌", new[] { "baud", "parity", "stopbits", "unit", "timeout", "as" })]
    [InlineData("connect rtu \"COM3\" baud 9600 unit 2 ▌", new[] { "parity", "stopbits", "timeout", "as" })]
    [InlineData("connect rtu \"COM3\" parity ▌", new[] { "N", "E", "O" })]
    [InlineData("connect rtu \"COM3\" baud ▌", new string[0])]
    [InlineData("option ▌", new[] { "byteorder", "addressing", "write_mode", "wait_every", "ascii_order" })]
    [InlineData("option byteorder = ▌", new[] { "ABCD", "CDAB", "BADC", "DCBA" })]
    [InlineData("option addressing = ▌", new[] { "zero_based", "one_based" })]
    [InlineData("option write_mode = ▌", new[] { "auto", "fc16" })]
    [InlineData("option wait_every = ▌", new string[0])]
    public void ConnectAndOption(string line, string[] expected)
    {
        Assert.Equal(expected, Texts(line));
        if (expected.Length > 0) Assert.True(At(line)!.TriggerOnEmptyPrefix);
    }

    [Theory]
    [InlineData("let a = hr[0]:▌", true)]
    [InlineData("let a = ir[10..13]:▌", true)]
    [InlineData("hr[100]:▌", true)]
    [InlineData("hr[0] = ir[i + 1]:▌", true)]
    [InlineData("log \"{hr[0]:▌", true)]
    [InlineData("let a = coil[0]:▌", false)]
    public void Types_AfterColon(string line, bool expected)
    {
        var r = At(C + line);
        Assert.Equal(expected, r is not null);
        if (!expected) return;
        Assert.Equal(new[] { "u16", "i16", "u32", "i32", "f32", "f64", "ascii" }, r!.Items.Select(i => i.Text));
        Assert.True(r.TriggerOnEmptyPrefix);
    }

    // ───────────── wait / expect / while / repeat ─────────────

    [Theory]
    [InlineData("wait hr[0] == 1 ▌", new[] { "for", "every", "timeout", "else", "and", "or" })]
    [InlineData("wait hr[0] == 1 for 10s ▌", new[] { "every", "timeout", "else" })]
    [InlineData("wait hr[0] == 1 every 50ms ▌", new[] { "timeout", "else" })]
    [InlineData("wait hr[0] == 1 timeout 1s ▌", new[] { "else" })]
    [InlineData("wait hr[0] == 1 else ▌", new[] { "fail" })]
    [InlineData("wait hr[0] == 1 else fail \"m\" ▌", new string[0])]
    [InlineData("expect hr[0] == 1 ▌", new[] { "else", "and", "or" })]
    [InlineData("expect hr[0] == 1 else ▌", new[] { "fail" })]
    [InlineData("while hr[0] < 3 ▌", new[] { "timeout", "and", "or" })]
    [InlineData("while hr[0] < 3 timeout 2s ▌", new string[0])]
    [InlineData("repeat 3 ▌", new[] { "as" })]
    [InlineData("repeat 3 as ▌", new string[0])]
    public void Clauses(string line, string[] expected) => Assert.Equal(expected, Texts(C + line));

    // ───────────── 運算式與變數 ─────────────

    [Theory]
    [InlineData("if ▌")]
    [InlineData("let a = ▌")]
    [InlineData("hr[0] = ▌")]
    [InlineData("hr[0] = hr[1] + ▌")]
    [InlineData("wait ▌")]
    [InlineData("wait di[0] == ▌")]
    [InlineData("if not ▌")]
    [InlineData("let a = (▌")]
    [InlineData("hr[▌")]
    [InlineData("log \"值 {▌")]
    [InlineData("log \"{{ 不是插值 }} {hr[0] + ▌")]
    public void Expression_Values(string line) => Assert.Equal(Values, Texts(C + line));

    [Theory]
    [InlineData("if hr[0] > 1 ▌", new[] { "and", "or" })]
    [InlineData("let a = hr[i ▌", new string[0])]          // 方括號內只能接運算子
    [InlineData("hr[0] ▌", new string[0])]                 // 寫入目標後面只能接 = 或 :
    [InlineData("hr[0] = 1 ▌", new[] { "and", "or" })]
    public void Expression_AfterOperand(string line, string[] expected) => Assert.Equal(expected, Texts(C + line));

    [Fact]
    public void Variables_FollowBlockScope()
    {
        var src = C + """
            let speed = 1
            repeat 3 as i {
                let inner = i
            }
            if true {
                let local = 2
                log "{local}"
            }
            let total = ▌
            """;
        var vars = At(src)!.Items.Where(i => i.Kind == CompletionKind.Variable).Select(i => i.Text);
        Assert.Equal(new[] { "speed" }, vars);

        var inside = C + "let speed = 1\nrepeat 3 as i {\n    let inner = i\n    log \"{▌";
        Assert.Equal(new[] { "i", "inner", "speed" },        // 內層區塊的變數在前
            At(inside)!.Items.Where(i => i.Kind == CompletionKind.Variable).Select(i => i.Text));
    }

    [Fact]
    public void ErrorVariables_OnlyInsideCatch()
    {
        var inCatch = Texts(C + "try {\n    hr[0] = 1\n} catch {\n    if true {\n        log \"{▌");
        Assert.Contains("error_code", inCatch);
        Assert.Contains("error_line", inCatch);
        var outside = Texts(C + "try {\n    hr[0] = 1\n} catch {\n    log \"a\"\n}\nlog \"{▌");
        Assert.DoesNotContain("error_code", outside);
    }

    // ───────────── 不補全的位置 ─────────────

    [Theory]
    [InlineData("// wa▌")]
    [InlineData("hr[0] = 1  # 註▌")]
    [InlineData("log \"wa▌")]
    [InlineData("log \"a {{ b▌")]
    [InlineData("delay 50▌")]
    [InlineData("delay 5s▌")]
    [InlineData("let a = hr[0].▌")]
    [InlineData("let a = hr[0..▌")]
    [InlineData("connect tcp \"192.168▌")]
    [InlineData("let ▌")]
    [InlineData("log ▌")]
    public void NoCompletion(string line) => Assert.Null(At(C + line));

    // ───────────── 前綴、篩選與是否跳出 ─────────────

    [Fact]
    public void Prefix_StartOffset_AndMatching()
    {
        var src = C + "    wa▌";
        var r = At(src)!;
        Assert.Equal("wa", r.Prefix);
        Assert.Equal(src.IndexOf("wa"), r.StartOffset);
        Assert.Equal("wait", r.Matching[0].Text);
        Assert.True(r.ShouldOpen(explicitRequest: false));

        var interp = C + "log \"x {sp▌";
        var ri = At("let speed = 1\n" + interp)!;
        Assert.Equal("sp", ri.Prefix);
        Assert.Equal("speed", ri.Matching[0].Text);
    }

    [Fact]
    public void Filter_PrefixFirstThenContains_IgnoreCase()
    {
        Assert.Equal(new[] { "unit", "wait" }, At(C + "it▌")!.Matching.Select(i => i.Text));
        Assert.Equal(new[] { "ON" }, At(C + "if on▌")!.Matching.Select(i => i.Text));        // 插入時改成正確大小寫
        Assert.Equal(new[] { "OFF" }, At(C + "if of▌")!.Matching.Select(i => i.Text));
        Assert.Equal(new[] { "repeat" }, At(C + "rep▌")!.Matching.Select(i => i.Text));
    }

    [Fact]
    public void ShouldOpen_Rules()
    {
        Assert.False(At(C + "loop▌")!.ShouldOpen(false));          // 只剩一個且已打完
        Assert.True(At(C + "loop▌")!.ShouldOpen(true));            // Ctrl+Space 仍然開
        Assert.False(At(C + "▌")!.ShouldOpen(false));               // 行首空白不自動跳出
        Assert.True(At(C + "▌")!.ShouldOpen(true));
        Assert.True(At(C + "option ▌")!.ShouldOpen(false));         // option 後面的空白會跳出
        Assert.False(At(C + "zzz▌")!.ShouldOpen(true));             // 沒有相符
        Assert.False(At(C + "if ▌")!.ShouldOpen(false));            // 運算式要打字才跳出
    }

    [Fact]
    public void WorksInBrokenScript()
    {
        // 前面有語法錯誤、大括號沒關，仍然能判斷情境
        var src = C + "let a = = 3\nloop {\n    if hr[0] > {\n    wa▌";
        Assert.Contains("wait", At(src)!.Matching.Select(i => i.Text));
        Assert.Contains("break", Texts(src));
    }

    // ───────────── 與語言的一致性 ─────────────

    private static IEnumerable<string> GrammarWords()
    {
        var vocab = ModScriptLexer.DefaultVocabulary;
        for (int i = 1; i <= 256; i++)   // 超出範圍時 GetLiteralName 回傳 null
        {
            var lit = vocab.GetLiteralName(i);
            if (lit is null) continue;
            var word = lit.Trim('\'');
            if (Regex.IsMatch(word, "^[A-Za-z][A-Za-z0-9_]*$")) yield return word;
        }
    }

    [Fact]
    public void EveryGrammarKeyword_HasDescription()
    {
        var words = GrammarWords().ToList();
        Assert.Contains("retry", words);
        foreach (var w in words)
            Assert.True(CompletionCatalog.Keywords.TryGetValue(w, out var d) && d.Length > 0, $"關鍵字 {w} 沒有說明");
    }

    [Fact]
    public void EveryCatalogKeyword_IsOfferedSomewhere()
    {
        string[] probes =
        [
            C + "▌", C + "loop {\n    ▌", C + "try {\n    hr[0] = 1\n} catch {\n    ▌",
            C + "if true {\n    log \"a\"\n} ▌", C + "if true {\n    log \"a\"\n} else ▌", C + "try {\n    hr[0] = 1\n} ▌",
            "connect ▌", "connect tcp \"h\" ▌", C + "let a = hr[0]:▌", C + "if ▌", C + "if hr[0] > 1 ▌",
            C + "wait hr[0] == 1 ▌", C + "wait hr[0] == 1 else ▌", C + "repeat 3 ▌", C + "option ▌",
            "connect rtu \"COM3\" ▌", C + "sub f() {\n    ▌",
        ];
        var offered = probes.SelectMany(Texts).ToHashSet();
        foreach (var k in CompletionCatalog.Keywords.Keys)
            Assert.True(offered.Contains(k), $"關鍵字 {k} 沒有出現在任何情境");
    }

    [Fact]
    public void ErrorKinds_And_ErrorVariables_MatchLanguage()
    {
        Assert.Equal(Enum.GetValues<ErrorKind>(), CompletionCatalog.ErrorKinds.Keys.OrderBy(k => k));
        Assert.Equal(Analyzer.ErrorVariables.Select(v => v.Name), CompletionCatalog.ErrorVariables.Keys);
    }

    [Fact]
    public void OptionAndConnectValues_PassAnalyzer()
    {
        foreach (var (key, values) in CompletionCatalog.OptionValues)
            foreach (var (value, _) in values)
                Assert.Empty(ScriptCompiler.Compile($"option {key} = {value}").Diagnostics);
        Assert.Equal(new[] { "byteorder", "addressing", "write_mode", "wait_every", "ascii_order" }, CompletionCatalog.OptionKeys.Keys);
        Assert.Empty(ScriptCompiler.Compile("option wait_every = 50ms").Diagnostics);
        foreach (var (p, _) in CompletionCatalog.ParityValues)
            Assert.Empty(ScriptCompiler.Compile($"connect rtu \"COM3\" baud 9600 parity {p} stopbits 1 unit 2 timeout 1s").Diagnostics);
    }
}
