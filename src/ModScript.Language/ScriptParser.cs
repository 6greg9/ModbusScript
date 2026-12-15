using Antlr4.Runtime;
using ModScript.Language.Ast;
using ModScript.Language.Grammar;

namespace ModScript.Language;

public sealed record ParseResult(ScriptNode? Script, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);
}

/// <summary>Parse 入口：原始碼 → AST + Diagnostic。</summary>
public static class ScriptParser
{
    public static ParseResult Parse(string source)
    {
        if (source.Length > 0 && source[0] == '﻿') source = source[1..];

        var diags = new List<Diagnostic>();
        var listener = new DiagnosticErrorListener(diags);

        var lexer = new ModScriptLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(listener);
        var tokens = new CommonTokenStream(lexer);
        tokens.Fill();

        var unclosed = FindUnbalancedBraces(tokens.GetTokens(), diags);

        var parser = new ModScriptParser(tokens);
        parser.RemoveErrorListeners();
        listener.SuppressEofErrors = unclosed;
        parser.AddErrorListener(listener);
        var tree = parser.script();

        if (diags.Any(d => d.IsError))
            return new ParseResult(null, Sorted(diags));

        var builder = new AstBuilder(diags);
        var ast = builder.BuildScript(tree);
        return new ParseResult(diags.Any(d => d.IsError) ? null : ast, Sorted(diags));
    }

    private static IReadOnlyList<Diagnostic> Sorted(List<Diagnostic> d) =>
        d.OrderBy(x => x.Span.StartLine).ThenBy(x => x.Span.StartCol).ToList();

    /// <summary>
    /// 缺 '}' 時 ANTLR 只會在 EOF 報錯；這裡另外指出是哪一個 '{' 沒有關閉。
    /// 回傳是否有未關閉的 '{'。
    /// </summary>
    private static bool FindUnbalancedBraces(IList<IToken> tokens, List<Diagnostic> diags)
    {
        var stack = new Stack<IToken>();
        foreach (var t in tokens)
        {
            if (t.Text == "{" && t.Type != ModScriptLexer.STRING) stack.Push(t);
            else if (t.Text == "}" && t.Type != ModScriptLexer.STRING && stack.Count > 0) stack.Pop();
        }
        foreach (var open in stack.Reverse())
        {
            diags.Add(new Diagnostic(Severity.Error, DiagnosticCodes.SyntaxError,
                "這個 '{' 沒有對應的 '}'", AstBuilder.SpanOf(open)));
        }
        return stack.Count > 0;
    }
}

/// <summary>把 ANTLR 的語法錯誤轉成 Diagnostic（不輸出到 console）。</summary>
internal sealed class DiagnosticErrorListener : IAntlrErrorListener<IToken>, IAntlrErrorListener<int>
{
    private readonly List<Diagnostic> _diags;
    public bool SuppressEofErrors { get; set; }

    public DiagnosticErrorListener(List<Diagnostic> diags) => _diags = diags;

    // lexer
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line,
        int charPositionInLine, string msg, RecognitionException e)
    {
        string text = "";
        if (recognizer is Lexer lx && lx.InputStream is ICharStream input)
        {
            var start = lx.TokenStartCharIndex;
            var stop = Math.Min(input.Index, input.Size - 1);
            if (start >= 0 && stop >= start) text = input.GetText(new Antlr4.Runtime.Misc.Interval(start, stop));
        }
        var message = text.StartsWith('"')
            ? "字串沒有結束（缺少結尾的 \"）"
            : $"無法辨識的字元 '{text}'";
        var len = Math.Max(1, text.Length);
        _diags.Add(new Diagnostic(Severity.Error, DiagnosticCodes.SyntaxError, message,
            new SourceSpan(line, charPositionInLine + 1, line, charPositionInLine + 1 + len)));
    }

    // parser
    public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line,
        int charPositionInLine, string msg, RecognitionException e)
    {
        if (offendingSymbol.Type == TokenConstants.EOF && SuppressEofErrors) return;

        // 行首的 ID 可能是裝置前綴（plc.hr[0] = 1，D-049），parser 會在下一個 token 才發現不是 '.'；
        // 這時把錯誤指回行首的 ID，訊息和以前一樣是「未知的陳述句」
        if (offendingSymbol.Type != ModScriptLexer.ID && offendingSymbol.Text != "."
            && PreviousToken(recognizer, offendingSymbol) is { Type: ModScriptLexer.ID } prevId && IsFirstOnLine(recognizer, prevId))
            offendingSymbol = prevId;

        string message;
        if (offendingSymbol.Type == TokenConstants.EOF)
            message = "檔案意外結束";
        else if (offendingSymbol.Type == ModScriptLexer.ID && IsFirstOnLine(recognizer, offendingSymbol))
            message = AssignmentHint(recognizer, offendingSymbol) ?? $"未知的陳述句或關鍵字 '{offendingSymbol.Text}'";
        else if (offendingSymbol.Type == ModScriptLexer.NL)
            message = $"這一行不完整：{Translate(msg)}";
        else
            message = $"語法錯誤：{Translate(msg)}";

        _diags.Add(new Diagnostic(Severity.Error, DiagnosticCodes.SyntaxError, message, AstBuilder.SpanOf(offendingSymbol)));
    }

    /// <summary>
    /// 行首是 <c>x += …</c>（其他語言的寫法）：提示改寫成 <c>x = x + …</c>（D-005）。<c>x = …</c> 是合法的指定（D-058）。
    /// </summary>
    private static string? AssignmentHint(IRecognizer recognizer, IToken id)
    {
        if (NextToken(recognizer, id) is not { } next) return null;
        var name = id.Text;
        if (next.Text is "+" or "-" or "*" or "/" or "%" && NextToken(recognizer, next) is { Text: "=" } eq
            && eq.StartIndex == next.StopIndex + 1)
            return $"沒有「{name} {next.Text}= …」的寫法；請寫成 {name} = {name} {next.Text} …";
        return null;
    }

    private static IToken? NextToken(IRecognizer recognizer, IToken tok)
    {
        if (recognizer is not Parser p || tok.TokenIndex < 0) return null;
        var stream = (ITokenStream)p.InputStream;
        for (int i = tok.TokenIndex + 1; i < stream.Size; i++)
        {
            var next = stream.Get(i);
            if (next.Channel == TokenConstants.DefaultChannel) return next;
        }
        return null;
    }

    private static IToken? PreviousToken(IRecognizer recognizer, IToken tok)
    {
        if (recognizer is not Parser p || tok.TokenIndex < 0) return null;
        var stream = (ITokenStream)p.InputStream;
        for (int i = tok.TokenIndex - 1; i >= 0; i--)
        {
            var prev = stream.Get(i);
            if (prev.Channel == TokenConstants.DefaultChannel) return prev;
        }
        return null;
    }

    private static bool IsFirstOnLine(IRecognizer recognizer, IToken tok)
    {
        if (recognizer is not Parser p) return false;
        var stream = (ITokenStream)p.InputStream;
        for (int i = tok.TokenIndex - 1; i >= 0; i--)
        {
            var prev = stream.Get(i);
            if (prev.Channel != TokenConstants.DefaultChannel) continue;
            return prev.Type == ModScriptLexer.NL || prev.Text == "{";
        }
        return true;
    }

    private static string Translate(string msg) => msg
        .Replace("\\r\\n", "換行").Replace("\\n", "換行").Replace("'\\r", "'")
        .Replace("mismatched input", "不預期的")
        .Replace("extraneous input", "多餘的")
        .Replace("no viable alternative at input", "無法解析")
        .Replace("missing", "缺少")
        .Replace("expecting", "，預期")
        .Replace(" at ", " 於 ");
}
