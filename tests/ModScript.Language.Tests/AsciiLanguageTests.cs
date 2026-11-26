using ModScript.Language;
using ModScript.Language.Ast;
using static ModScript.Language.Tests.ParserTests;

namespace ModScript.Language.Tests;

/// <summary>:ascii 的語法與靜態檢查（D-047）。</summary>
public class AsciiLanguageTests
{
    private const string C = "connect tcp \"127.0.0.1\"\n";

    private static IEnumerable<string> Codes(string src) => ScriptCompiler.Compile(src).Diagnostics.Select(d => d.Code);

    [Fact]
    public void Parse_AsciiType()
    {
        var w = Assert.IsType<WriteStmt>(ParseOk(C + "hr[0..4]:ascii = \"OK\"").Body[1]);
        Assert.Equal(DataType.Ascii, w.Target.Type);
        Assert.Equal(1, DataType.Ascii.RegisterCount());
        Assert.Equal("ascii", DataType.Ascii.Keyword());
        ParseErrors(C + "let ascii = 1");   // 保留字
    }

    [Theory]
    [InlineData("let m = hr[0..4]:ascii\nif m == \"A\" {\n    log \"{m}\"\n}")]
    [InlineData("let m = ir[3]:ascii\nlog \"{m}\"")]
    [InlineData("hr[0..2]:ascii = \"ABCDE\"")]              // 長度在執行期檢查
    [InlineData("option ascii_order = BA\noption ascii_order = AB")]
    [InlineData("let m = hr[0..124]:ascii\nlog \"{m}\"")]    // 上限 125 個暫存器
    public void Valid(string body) => Assert.Empty(ScriptCompiler.Compile(C + body).Diagnostics);

    [Theory]
    [InlineData("let m = coil[0..3]:ascii\nlog \"{m}\"", DiagnosticCodes.ModifierOnBitSpace)]
    [InlineData("let m = hr[0].1:ascii\nlog \"{m}\"", DiagnosticCodes.InvalidModifierCombination)]
    [InlineData("option ascii_order = CD", DiagnosticCodes.InvalidOption)]
    [InlineData("let m = hr[0..125]:ascii\nlog \"{m}\"", DiagnosticCodes.InvalidRange)]
    public void Errors(string body, string code) => Assert.Contains(code, Codes(C + body));

    [Fact]
    public void Format_KeepsAsciiTight() =>
        Assert.Equal(C + "let m = hr[0..4]:ascii\nlog \"{m}\"\n", ScriptFormatter.Format(C + "let m = hr[ 0 .. 4 ] : ascii\nlog \"{m}\"\n").Text);
}
