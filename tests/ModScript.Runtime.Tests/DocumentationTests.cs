using System.Reflection;
using System.Text.RegularExpressions;
using ModScript.Language;
using ModScript.Runtime;

namespace ModScript.Runtime.Tests;

/// <summary>
/// 文件與實作一致性：給人與 AI agent 讀的文件（skills/modscript、docs/wiki、README、AGENTS.md）
/// 中的 ```mbs 範例必須真的能通過靜態檢查，診斷代碼表必須涵蓋所有代碼。
/// </summary>
public class DocumentationTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModScript.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static string SkillDir => Path.Combine(Root, "skills", "modscript");

    private static IEnumerable<string> DocFiles() =>
        Directory.GetFiles(SkillDir, "*.md", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(Root, "docs", "wiki"), "*.md"))
            .Append(Path.Combine(Root, "README.md"))
            .Append(Path.Combine(Root, "AGENTS.md"));

    public sealed record Snippet(string File, int Line, string Code)
    {
        public override string ToString() => $"{Path.GetFileName(File)}:{Line}";
    }

    private static readonly Regex Fence = new(@"^```mbs[ \t]*\n(.*?)^```[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline);

    public static IEnumerable<object[]> Snippets()
    {
        foreach (var file in DocFiles())
        {
            var text = File.ReadAllText(file).Replace("\r\n", "\n");
            foreach (Match m in Fence.Matches(text))
            {
                var line = text[..m.Index].Count(c => c == '\n') + 2;   // 程式碼第一行
                yield return [new Snippet(file, line, m.Groups[1].Value)];
            }
        }
    }

    [Fact]
    public void Snippets_AreFound()
    {
        Assert.True(Snippets().Count() >= 20, $"只找到 {Snippets().Count()} 個 ```mbs 範例");
    }

    [Theory]
    [MemberData(nameof(Snippets))]
    public void Snippet_MatchesAnalyzer(Snippet s)
    {
        var result = ScriptCompiler.Compile(s.Code);
        var first = s.Code.Split('\n')[0].Trim();
        var where = $"{s}\n{string.Join("\n", result.Diagnostics)}";
        if (first.StartsWith("// expect:"))
        {
            var expected = first["// expect:".Length..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Order().ToList();
            var actual = result.Diagnostics.Where(d => d.IsError).Select(d => d.Code).Distinct().Order().ToList();
            Assert.True(expected.SequenceEqual(actual), $"預期 {string.Join(",", expected)}，實際 {string.Join(",", actual)}\n{where}");
        }
        else
        {
            Assert.True(result.Diagnostics.Count == 0, $"範例應該沒有任何錯誤或警告：\n{where}");
            var formatted = ScriptFormatter.Format(s.Code).Text;
            Assert.True(formatted == s.Code, $"{s} 範例不是格式化後的樣子（modscript fmt 的結果）：\n{formatted}");
        }
    }

    // ───────────── 實際執行（D-042） ─────────────

    private static readonly TimeSpan RunCap = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 用全新的模擬裝置（全部為 0）執行，最多 1 秒，超過就 Stop（finally 照常執行）。
    /// 回傳 script 本身的錯誤（script / internal 類別，含 finally 內的）；
    /// expect / wait 逾時、Modbus 錯誤是模擬裝置的狀態與真實裝置不同，不算；被 try 攔截的是刻意示範，也不算。
    /// </summary>
    private static async Task<string?> RunInSimulator(string name, string code)
    {
        var compiled = ScriptCompiler.Compile(code);
        if (compiled.Script is null || compiled.HasErrors) return null;   // 靜態檢查由其他測試負責
        using var control = new ExecutionControl();
        var interp = new Interpreter(compiled.Script, new Transport.DelegateTransportFactory(_ => new Transport.FakeTransport()), control);
        var run = interp.RunAsync();
        if (await Task.WhenAny(run, Task.Delay(RunCap)) != run) control.Stop();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(20));

        static bool IsScriptError(Language.Diagnostic? d) =>
            d is not null && RuntimeCodes.KindOf(d.Code) is Language.Ast.ErrorKind.Script or Language.Ast.ErrorKind.Internal;
        if (IsScriptError(result.Error)) return $"{name}: L{result.Error!.Span.StartLine} {result.Error.Code} {result.Error.Message}";
        if (IsScriptError(result.Finally?.Error)) return $"{name}: finally L{result.Finally!.Error!.Span.StartLine} {result.Finally.Error.Code} {result.Finally.Error.Message}";
        return null;
    }

    private static async Task AssertAllRun(IEnumerable<(string Name, string Code)> scripts)
    {
        var list = scripts.ToList();
        var failures = (await Task.WhenAll(list.Select(s => RunInSimulator(s.Name, s.Code)))).Where(f => f is not null).ToList();
        Assert.True(failures.Count == 0, "範例執行時發生 script 錯誤（模擬裝置）：\n" + string.Join("\n", failures));
    }

    [Fact]
    public Task Snippets_RunWithoutScriptErrors() =>
        AssertAllRun(Snippets().Select(o => (Snippet)o[0])
            .Where(s => !s.Code.TrimStart().StartsWith("// expect:"))
            .Select(s => (s.ToString(), s.Code)));

    [Fact]
    public Task Examples_RunWithoutScriptErrors() =>
        AssertAllRun(Directory.GetFiles(Path.Combine(Root, "examples"), "*.mbs")
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f))));

    [Fact]
    public async Task RunCheck_CatchesScriptErrors_ButNotDeviceState()
    {
        Assert.NotNull(await RunInSimulator("t", "connect tcp \"h\"\nlet s = \"a\"\nlet t = s + 1"));            // MS3201
        Assert.NotNull(await RunInSimulator("t", "connect tcp \"h\"\nlog \"a\"\nfinally {\n    hr[0] = 70000\n}"));   // finally 內 MS3202
        Assert.Null(await RunInSimulator("t", "connect tcp \"h\"\nexpect di[0] == ON"));                       // 裝置狀態：不算
        Assert.Null(await RunInSimulator("t", "connect tcp \"h\"\nloop {\n    delay 10ms\n}"));               // 跑不完：停止，不算
        Assert.Null(await RunInSimulator("t", "connect tcp \"h\"\ntry {\n    hr[0] = 70000\n} catch script {\n    log \"x\"\n}"));   // 刻意示範
    }

    [Fact]
    public void DiagnosticsDoc_CoversEveryCode()
    {
        var doc = File.ReadAllText(Path.Combine(SkillDir, "references", "diagnostics.md"));
        static IEnumerable<string> Codes(Type t) => t.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);
        var codes = Codes(typeof(DiagnosticCodes)).Concat(Codes(typeof(RuntimeCodes))).ToList();
        Assert.True(codes.Count > 25);
        var missing = codes.Where(c => !doc.Contains($"| {c} |")).ToList();
        Assert.True(missing.Count == 0, "diagnostics.md 缺少：" + string.Join(", ", missing));
    }

    private static Dictionary<string, string> Frontmatter(string path)
    {
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        Assert.StartsWith("---\n", text);
        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        Assert.True(end > 0, $"{path} 的 frontmatter 沒有結束");
        return text[4..end].Split('\n')
            .Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());
    }

    [Fact]
    public void Skill_Frontmatter_IsValid_AndStubMatches()
    {
        var main = Frontmatter(Path.Combine(SkillDir, "SKILL.md"));
        Assert.Equal("modscript", main["name"]);
        Assert.Matches("^[a-z0-9-]+$", main["name"]);                 // Agent Skills：小寫、數字、連字號
        Assert.InRange(main["description"].Length, 50, 1024);
        var stub = Frontmatter(Path.Combine(Root, ".claude", "skills", "modscript", "SKILL.md"));
        Assert.Equal(main["name"], stub["name"]);
        Assert.Equal(main["description"], stub["description"]);
    }

    [Fact]
    public void RelativeLinks_InDocs_Exist()
    {
        var link = new Regex(@"\]\((?!https?:|#)([^)#\s]+)");
        var files = DocFiles().Append(Path.Combine(Root, "llms.txt"));
        var broken = new List<string>();
        foreach (var f in files)
        {
            foreach (Match m in link.Matches(File.ReadAllText(f)))
            {
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f)!, m.Groups[1].Value));
                if (!File.Exists(target) && !Directory.Exists(target)) broken.Add($"{Path.GetFileName(f)} → {m.Groups[1].Value}");
            }
        }
        Assert.True(broken.Count == 0, "壞掉的連結：\n" + string.Join("\n", broken));
    }
}
