using System.Text;
using Antlr4.Runtime;
using ModScript.Language.Grammar;

namespace ModScript.Language;

/// <summary>
/// 格式化結果。有語法錯誤時 <see cref="Text"/> 為 null，錯誤在 <see cref="Diagnostics"/>。
/// <see cref="LineMap"/>[原始行號 - 1] = 格式化後的行號（1-based）。連續空行壓成一行時都對應到保留的那一行；
/// 整段被移除的空行（區塊開頭 / 結尾、檔案開頭）對應到下一個保留的行，檔案結尾的空行對應到最後一行。
/// </summary>
public sealed record FormatResult(string? Text, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<int> LineMap)
{
    public bool Succeeded => Text is not null;

    /// <summary>原始行號 → 格式化後的行號（超出範圍時夾在最後一行）。</summary>
    public int MapLine(int originalLine) =>
        LineMap.Count == 0 ? 1 : LineMap[Math.Clamp(originalLine, 1, LineMap.Count) - 1];
}

/// <summary>
/// ModScript formatter（D-043）。以 token 為單位逐行處理，不改變任何 token 的內容：
/// - 依區塊深度縮排 4 格；以 <c>}</c> 開頭的行少一層。
/// - token 之間的空白：二元運算子、<c>=</c>、關鍵字前後一個空格；<c>,</c> 後一個空格；
///   <c>( ) [ ] .. . :</c> 內側不留空格；一元 <c>-</c> <c>~</c> 與運算元相連；<c>hr[</c>、<c>name(</c> 相連。
/// - 註解原樣保留；行尾註解盡量維持原本的欄位（放不下時與程式碼間隔 2 格）。
/// - 去掉行尾空白；連續空行壓成一行；區塊開頭與結尾的空行、檔案開頭的空行移除；檔案以一個換行結束。
/// - 字串（含插值內容）不變動。
/// 有語法錯誤時不格式化。
/// </summary>
public static class ScriptFormatter
{
    public const string Indent = "    ";

    private sealed record Line(List<IToken> Code, IToken? Comment, int OriginalLine);

    public static FormatResult Format(string source)
    {
        var parsed = ScriptParser.Parse(source);
        if (parsed.HasErrors) return new FormatResult(null, parsed.Diagnostics, []);

        var hadBom = source.Length > 0 && source[0] == '﻿';
        var text = hadBom ? source[1..] : source;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";

        var lexer = new ModScriptLexer(new AntlrInputStream(text));
        lexer.RemoveErrorListeners();
        var tokens = lexer.GetAllTokens();

        // 依 NL 切成原始的行
        var lines = new List<Line>();
        var code = new List<IToken>();
        IToken? comment = null;
        int lineNo = 1;
        foreach (var t in tokens)
        {
            if (t.Type == ModScriptLexer.NL)
            {
                lines.Add(new Line(code, comment, lineNo));
                code = new List<IToken>();
                comment = null;
                lineNo = t.Line + 1;
                continue;
            }
            if (t.Type == ModScriptLexer.COMMENT) comment = t;
            else code.Add(t);
        }
        lines.Add(new Line(code, comment, lineNo));
        var originalLineCount = text.Split('\n').Length;

        // 產生輸出
        var output = new List<string>();
        var map = new int[originalLineCount];
        var pendingBlank = new List<int>();      // 尚未決定去留的空行（原始行號）
        int depth = 0;
        bool lastWasOpen = true;                 // 檔案開頭視同區塊開頭：前導空行移除

        void MapPendingTo(int newLine)
        {
            foreach (var l in pendingBlank) map[l - 1] = newLine;
            pendingBlank.Clear();
        }

        foreach (var line in lines)
        {
            if (line.Code.Count == 0 && line.Comment is null)
            {
                pendingBlank.Add(line.OriginalLine);
                continue;
            }

            bool startsWithClose = line.Code.Count > 0 && line.Code[0].Text == "}";
            int lineDepth = Math.Max(0, startsWithClose ? depth - 1 : depth);

            // 空行：區塊開頭之後、區塊結尾之前不保留；其他地方連續空行壓成一行
            if (pendingBlank.Count > 0 && !lastWasOpen && !startsWithClose)
            {
                output.Add("");
                MapPendingTo(output.Count);
            }
            MapPendingTo(output.Count + 1);

            var sb = new StringBuilder();
            sb.Append(string.Concat(Enumerable.Repeat(Indent, lineDepth)));
            sb.Append(JoinTokens(line.Code));
            if (line.Comment is { } c)
            {
                var commentText = c.Text.TrimEnd();
                if (line.Code.Count == 0)
                {
                    sb.Append(commentText);
                }
                else
                {
                    int originalColumn = c.Column;                 // 0-based
                    int minColumn = sb.Length + 2;
                    int column = originalColumn >= sb.Length + 1 ? originalColumn : minColumn;
                    sb.Append(' ', column - sb.Length);
                    sb.Append(commentText);
                }
            }
            output.Add(sb.ToString().TrimEnd());
            map[line.OriginalLine - 1] = output.Count;

            foreach (var t in line.Code)
            {
                if (t.Text == "{") depth++;
                else if (t.Text == "}") depth = Math.Max(0, depth - 1);
            }
            lastWasOpen = line.Code.Count > 0 && line.Code[^1].Text == "{";
        }
        // 檔案結尾的空行移除，對應到最後一行
        MapPendingTo(Math.Max(1, output.Count));
        for (int i = 0; i < map.Length; i++) if (map[i] == 0) map[i] = Math.Max(1, output.Count);

        var result = string.Join(newline, output) + (output.Count > 0 ? newline : "");
        return new FormatResult((hadBom ? "﻿" : "") + result, parsed.Diagnostics, map);
    }

    /// <summary>已經是格式化後的樣子（語法錯誤時回傳 false）。</summary>
    public static bool IsFormatted(string source) =>
        Format(source) is { Text: { } t } && t == source;

    // ───────────── token 之間的空白 ─────────────

    private static readonly HashSet<string> NoSpaceBefore = [")", "]", ",", "..", ".", ":"];
    private static readonly HashSet<string> NoSpaceAfter = ["(", "[", "..", ".", ":"];
    private static readonly HashSet<string> AddressSpaces = ["coil", "di", "hr", "ir"];
    private static readonly HashSet<string> OperandEndKeywords = ["ON", "OFF", "true", "false", "elapsed", "u16", "i16", "u32", "i32", "f32", "f64", "ascii"];

    /// <summary>token 是否為運算元的結尾（決定後面的 - 是二元還是一元）。</summary>
    private static bool EndsOperand(IToken t) =>
        t.Type is ModScriptLexer.INT or ModScriptLexer.HEX or ModScriptLexer.FLOAT or ModScriptLexer.DURATION
            or ModScriptLexer.STRING or ModScriptLexer.ID
        || t.Text is ")" or "]"
        || OperandEndKeywords.Contains(t.Text);

    private static string JoinTokens(List<IToken> tokens)
    {
        var sb = new StringBuilder();
        IToken? prev = null;
        bool prevUnary = false;
        foreach (var t in tokens)
        {
            if (prev is not null && NeedsSpace(prev, prevUnary, t)) sb.Append(' ');
            sb.Append(t.Text);
            prevUnary = t.Text is "-" or "~" && (prev is null || !EndsOperand(prev));
            prev = t;
        }
        return sb.ToString();
    }

    private static bool NeedsSpace(IToken prev, bool prevUnary, IToken cur)
    {
        if (prevUnary) return false;
        if (NoSpaceBefore.Contains(cur.Text)) return false;
        if (NoSpaceAfter.Contains(prev.Text)) return false;
        if (cur.Text == "[" && AddressSpaces.Contains(prev.Text)) return false;
        if (cur.Text == "(" && prev.Type == ModScriptLexer.ID) return false;   // 副程式名稱與 ( 相連（D-051）
        return true;
    }
}
