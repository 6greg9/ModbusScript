using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ModScript.Language;
using ModScript.Language.Ast;

namespace ModScript.Language.Tests;

public class FormatterTests
{
    private static string Fmt(string src)
    {
        var r = ScriptFormatter.Format(src);
        Assert.True(r.Succeeded, string.Join("\n", r.Diagnostics));
        return r.Text!;
    }

    /// <summary>AST 結構（忽略所有 SourceSpan），用來確認格式化不改變語意。</summary>
    internal static string Shape(object? node)
    {
        var sb = new StringBuilder();
        Write(node, sb);
        return sb.ToString();

        static void Write(object? o, StringBuilder sb)
        {
            switch (o)
            {
                case null: sb.Append("null"); return;
                case string s: sb.Append('"').Append(s).Append('"'); return;
                case SourceSpan: return;
                case IEnumerable e when o is not string:
                    sb.Append('[');
                    foreach (var item in e) { Write(item, sb); sb.Append(','); }
                    sb.Append(']');
                    return;
            }
            var type = o.GetType();
            if (type.IsPrimitive || type.IsEnum || o is TimeSpan or decimal)
            {
                sb.Append(o);
                return;
            }
            if (Nullable.GetUnderlyingType(type) is not null) { sb.Append(o); return; }
            sb.Append(type.Name).Append('{');
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                if (p.PropertyType == typeof(SourceSpan) || p.PropertyType == typeof(SourceSpan?)) continue;
                if (p.Name is "EqualityContract" or "PlainText" or "EffectiveType" or "IsRange") continue;
                sb.Append(p.Name).Append('=');
                Write(p.GetValue(o), sb);
                sb.Append(';');
            }
            sb.Append('}');
        }
    }

    private static List<string> Comments(string src) =>
        Regex.Matches(src.Replace("\r\n", "\n"), @"(//|#)[^\n]*").Select(m => m.Value.TrimEnd())
            .Where(c => !c.StartsWith("#") || true).ToList();

    private static void AssertPreservesMeaning(string src)
    {
        var formatted = Fmt(src);
        var before = ScriptParser.Parse(src);
        var after = ScriptParser.Parse(formatted);
        Assert.True(after.Script is not null, $"格式化後無法解析：\n{formatted}\n{string.Join("\n", after.Diagnostics)}");
        Assert.Equal(Shape(before.Script), Shape(after.Script));
        Assert.Equal(Fmt(formatted), formatted);                                  // 冪等
        Assert.Equal(Comments(src).Select(c => c.Trim()), Comments(formatted).Select(c => c.Trim()));
    }

    // ───────────── 規則 ─────────────

    [Fact]
    public void Indentation_AndOperatorSpacing()
    {
        var src = "connect tcp \"h\"\nrepeat 10 as i{\nhr[400+i]=i*10\n  if ir[20]>900{\n        log \"x\"\nbreak\n}else{\nlet a=-i\n}\n}\n";
        Assert.Equal("""
            connect tcp "h"
            repeat 10 as i {
                hr[400 + i] = i * 10
                if ir[20] > 900 {
                    log "x"
                    break
                } else {
                    let a = -i
                }
            }

            """.Replace("\r\n", "\n"), Fmt(src));
    }

    [Theory]
    [InlineData("let a=hr[ 0 .. 3 ] : f32", "let a = hr[0..3]:f32")]
    [InlineData("let a = hr [0] . 3", "let a = hr[0].3")]
    [InlineData("let a=[1,2 ,3]", "let a = [1, 2, 3]")]
    [InlineData("let a=( 1+2 )*-3", "let a = (1 + 2) * -3")]
    [InlineData("let a=~0x1&0xFFFF", "let a = ~0x1 & 0xFFFF")]
    [InlineData("let a=1<<2|4>>1", "let a = 1 << 2 | 4 >> 1")]
    [InlineData("let a=not 1==2 and 3<=4 or 5!=6", "let a = not 1 == 2 and 3 <= 4 or 5 != 6")]
    [InlineData("let a=hr[0]:i16-1", "let a = hr[0]:i16 - 1")]
    [InlineData("let a=ON==1", "let a = ON == 1")]
    [InlineData("let a = x -1", "let a = x - 1")]
    [InlineData("wait   coil[1]   every 100ms timeout 5s else   fail \"a  b\"", "wait coil[1] every 100ms timeout 5s else fail \"a  b\"")]
    [InlineData("log \"{ a+b }  {{x}}\"", "log \"{ a+b }  {{x}}\"")]      // 字串內容不動
    [InlineData("connect rtu \"COM3\"  baud 9600 parity E", "connect rtu \"COM3\" baud 9600 parity E")]
    [InlineData("option byteorder=CDAB", "option byteorder = CDAB")]
    [InlineData("let a = hr[i..i+1]", "let a = hr[i..i + 1]")]
    public void TokenSpacing(string input, string expected) =>
        Assert.Equal(expected + "\n", Fmt(input));

    [Fact]
    public void BlankLines_KeptInside_TrimmedAtFileEnds()
    {
        // 中間的空行（連續的、區塊開頭與結尾的）原樣保留，只含空白的行變成空行
        var body = "// head\n\n\n\nlet a = 1\nif a == 1 {\n\n    log \"x\"\n\n\n    log \"y\"\n\n}\n\n\n\nlog \"{a}\"\n";
        Assert.Equal(body, Fmt("\n  \n" + body.Replace("{\n\n", "{\n    \t\n") + "\n  \n"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("\n  \n\n")]
    public void OnlyBlankLines_BecomesEmpty(string src)
    {
        var r = ScriptFormatter.Format(src);
        Assert.Equal("", r.Text);
        Assert.Equal(1, r.MapLine(2));
    }

    [Fact]
    public void Comments_KeepColumn_WhenTheyFit()
    {
        var src = "connect tcp \"h\"\ncoil[0]=ON            // FC05\nhr[300..303]=[1,2,3,4] // FC16\nhr[1] = 1 // 太近\n";
        Assert.Equal(
            "connect tcp \"h\"\n" +
            "coil[0] = ON          // FC05\n" +
            "hr[300..303] = [1, 2, 3, 4]  // FC16\n" +   // 原欄位放不下 → 間隔 2 格
            "hr[1] = 1 // 太近\n", Fmt(src));
    }

    [Fact]
    public void Comment_TooClose_GetsTwoSpaces()
    {
        // 原本註解在第 10 欄，但格式化後程式碼變長，放不下 → 間隔 2 格
        Assert.Equal("let total = 1 + 2  # sum\n", Fmt("let total=1+2# sum"));
    }

    [Fact]
    public void CommentOnlyLines_FollowIndentation()
    {
        var src = "loop {\n// inside\n        delay 1s\n    // trailing in block\n}\n# end";
        Assert.Equal("loop {\n    // inside\n    delay 1s\n    // trailing in block\n}\n# end\n", Fmt(src));
    }

    [Fact]
    public void KeepsCrLf_AndTrailingWhitespaceRemoved()
    {
        Assert.Equal("let a = 1\r\nlog \"{a}\"\r\n", Fmt("let a = 1   \r\nlog \"{a}\"\t\r\n"));
    }

    [Fact]
    public void Finally_IsFormatted()
    {
        var src = "connect tcp \"h\"\nlog \"x\"\nfinally{\ncoil[0]=OFF\n}";
        Assert.Equal("connect tcp \"h\"\nlog \"x\"\nfinally {\n    coil[0] = OFF\n}\n", Fmt(src));
    }

    [Fact]
    public void SyntaxError_IsNotFormatted()
    {
        var r = ScriptFormatter.Format("let a = \nloop { delay 1s }");
        Assert.False(r.Succeeded);
        Assert.Null(r.Text);
        Assert.All(r.Diagnostics.Where(d => d.IsError), d => Assert.Equal(DiagnosticCodes.SyntaxError, d.Code));
        Assert.False(ScriptFormatter.IsFormatted("let a = "));
    }

    [Fact]
    public void AnalyzerErrors_StillFormat()
    {
        // 只有靜態檢查錯誤（不是語法錯誤）仍然可以格式化
        Assert.Equal("delay 5\n", Fmt("delay   5"));
    }

    [Fact]
    public void LineMap_FollowsRemovedBlankLines()
    {
        var r = ScriptFormatter.Format("\n\nlet a = 1\n\n\n\nlog \"{a}\"\n\n\n");
        Assert.Equal("let a = 1\n\n\n\nlog \"{a}\"\n", r.Text);
        Assert.Equal(1, r.MapLine(3));      // let
        Assert.Equal(5, r.MapLine(7));      // log
        Assert.Equal(1, r.MapLine(1));      // 開頭的空行 → 第一行
        Assert.Equal(2, r.MapLine(4));      // 中間的空行保留
        Assert.Equal(3, r.MapLine(5));
        Assert.Equal(5, r.MapLine(8));      // 結尾的空行 → 最後一行
        Assert.Equal(5, r.MapLine(99));
    }

    [Fact]
    public void Bom_IsKept()
    {
        Assert.Equal("﻿let a = 1\n", Fmt("﻿let a=1"));
    }

    // ───────────── 語意不變、冪等、註解保留 ─────────────

    public static IEnumerable<object[]> ExampleFiles() =>
        Directory.GetFiles(ParserTests.ExamplesDir, "*.mbs").Select(f => new object[] { Path.GetFileName(f) });

    [Theory]
    [MemberData(nameof(ExampleFiles))]
    public void Examples_AreAlreadyFormatted(string name)
    {
        var src = File.ReadAllText(Path.Combine(ParserTests.ExamplesDir, name));
        AssertPreservesMeaning(src);
        var formatted = Fmt(src);
        Assert.True(formatted == src.Replace("\r\n", "\n") || formatted == src, $"{name} 不是格式化後的樣子：\n{formatted}");
    }

    [Theory]
    [MemberData(nameof(ExampleFiles))]
    public void Examples_Scrambled_RoundTrip(string name)
    {
        // 把範例弄亂（縮排、空白、空行），格式化後語意必須相同、冪等、註解全部保留
        var src = File.ReadAllText(Path.Combine(ParserTests.ExamplesDir, name)).Replace("\r\n", "\n");
        var scrambled = new StringBuilder();
        foreach (var line in src.Split('\n'))
        {
            var t = line.Trim();
            var commentAt = t.IndexOf("//", StringComparison.Ordinal);
            var codePart = commentAt >= 0 ? t[..commentAt] : t;
            var commentPart = commentAt >= 0 ? t[commentAt..] : "";
            if (!codePart.Contains('"'))
                codePart = codePart.Replace(" = ", "=").Replace(" + ", "+").Replace(", ", ",").Replace(" == ", "==");
            scrambled.Append('\t').Append(codePart.TrimEnd()).Append(commentPart.Length > 0 ? " " + commentPart : "").Append("  \n\n");
        }
        AssertPreservesMeaning(scrambled.ToString());
    }
}
