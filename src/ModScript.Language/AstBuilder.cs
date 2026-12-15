using System.Globalization;
using System.Text;
using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using ModScript.Language.Ast;
using ModScript.Language.Grammar;
using P = ModScript.Language.Grammar.ModScriptParser;

namespace ModScript.Language;

/// <summary>ANTLR parse tree → AST。AST 不含任何 ANTLR 型別。</summary>
internal sealed class AstBuilder
{
    private readonly List<Diagnostic> _diagnostics;

    public AstBuilder(List<Diagnostic> diagnostics) => _diagnostics = diagnostics;

    // ───────────── spans ─────────────

    internal static SourceSpan SpanOf(IToken t)
    {
        var len = t.Type == TokenConstants.EOF ? 0 : Math.Max(1, t.StopIndex - t.StartIndex + 1);
        return new SourceSpan(t.Line, t.Column + 1, t.Line, t.Column + 1 + len);
    }

    internal static SourceSpan SpanOf(ParserRuleContext ctx)
    {
        var start = ctx.Start;
        var stop = ctx.Stop ?? ctx.Start;
        if (stop.TokenIndex < start.TokenIndex) stop = start;
        var a = SpanOf(start);
        var b = SpanOf(stop);
        return new SourceSpan(a.StartLine, a.StartCol, b.EndLine, b.EndCol);
    }

    private static SourceSpan SpanOf(ITerminalNode n) => SpanOf(n.Symbol);

    private void Error(string message, SourceSpan span) =>
        _diagnostics.Add(new Diagnostic(Severity.Error, DiagnosticCodes.SyntaxError, message, span));

    // ───────────── script / block ─────────────

    public ScriptNode BuildScript(P.ScriptContext ctx)
    {
        var body = ctx.stmt().Select(BuildStmt).ToList();
        FinallyBlock? fin = null;
        if (ctx.finallyBlock() is { } f)
            fin = new FinallyBlock(BuildBlock(f.block()), SpanOf(f));
        return new ScriptNode(body, fin, SpanOf(ctx));
    }

    private Block BuildBlock(P.BlockContext ctx) =>
        new(ctx.stmt().Select(BuildStmt).ToList(), SpanOf(ctx));

    // ───────────── statements ─────────────

    private Stmt BuildStmt(P.StmtContext ctx)
    {
        var child = (ParserRuleContext)ctx.GetChild(0);
        return child switch
        {
            P.ConnectStmtContext c => BuildConnect(c),
            P.UnitStmtContext c => new UnitStmt(BuildExpr(c.expr()), SpanOf(c)),
            P.OptionStmtContext c => BuildOption(c),
            P.WriteStmtContext c => new WriteStmt(BuildRegRef(c.regRef()), BuildExpr(c.expr()), SpanOf(c)),
            P.LetStmtContext c => new LetStmt(c.ID().GetText(), SpanOf(c.ID()), BuildExpr(c.expr()), SpanOf(c)),
            P.AssignStmtContext c => new LetStmt(c.ID().GetText(), SpanOf(c.ID()), BuildExpr(c.expr()), SpanOf(c), IsAssignment: true),
            P.ConstStmtContext c => new ConstDecl(c.ID().GetText(), SpanOf(c.ID()), BuildExpr(c.expr()), SpanOf(c)),
            P.WaitStmtContext c => BuildWait(c),
            P.DelayStmtContext c => new DelayStmt(BuildExpr(c.expr()), SpanOf(c)),
            P.ExpectStmtContext c => new ExpectStmt(BuildExpr(c.expr()), c.failStmt() is { } f ? BuildFail(f) : null, SpanOf(c)),
            P.FailStmtContext c => BuildFail(c),
            P.LogStmtContext c => new LogStmt(BuildString(c.STRING().Symbol), SpanOf(c)),
            P.IfStmtContext c => BuildIf(c),
            P.RepeatStmtContext c => new RepeatStmt(
                BuildExpr(c.expr()),
                c.ID()?.GetText(),
                c.ID() is { } id ? SpanOf(id) : null,
                BuildBlock(c.block()),
                SpanOf(c)),
            P.WhileStmtContext c => new WhileStmt(
                BuildExpr(c.expr(0)),
                c.expr().Length > 1 ? BuildExpr(c.expr(1)) : null,
                BuildBlock(c.block()),
                SpanOf(c)),
            P.LoopStmtContext c => new LoopStmt(BuildBlock(c.block()), SpanOf(c)),
            P.BreakStmtContext c => new BreakStmt(SpanOf(c)),
            P.ContinueStmtContext c => new ContinueStmt(SpanOf(c)),
            P.TryStmtContext c => BuildTry(c),
            P.RetryStmtContext c => new RetryStmt(SpanOf(c)),
            P.SubDeclContext c => new SubDecl(
                c.name.Text,
                SpanOf(c.name),
                c.ID().Skip(1).Select(p => new SubParam(p.GetText(), SpanOf(p))).ToList(),
                BuildBlock(c.block()),
                SpanOf(c)),
            P.CallStmtContext c => new CallStmt(BuildCall(c.call()), SpanOf(c)),
            P.ReturnStmtContext c => new ReturnStmt(c.expr() is { } rv ? BuildExpr(rv) : null, SpanOf(c)),
            _ => throw new InvalidOperationException($"未處理的陳述句 {child.GetType().Name}"),
        };
    }

    private ConnectStmt BuildConnect(P.ConnectStmtContext c)
    {
        var kind = c.transport.Text == "tcp" ? TransportKind.Tcp : TransportKind.Rtu;
        var target = BuildString(c.STRING().Symbol);
        var opts = new List<ConnectOption>();
        foreach (var o in c.connOpt())
        {
            Expr? lit = o.literal() is { } l ? BuildLiteral(l) : null;
            string? name = lit is null ? o.ID().LastOrDefault()?.GetText() : null;
            opts.Add(new ConnectOption(o.key.Text, lit, name, SpanOf(o.key), SpanOf(o)));
        }
        return c.device is { } dev
            ? new ConnectStmt(kind, target, opts, SpanOf(c), dev.Text, SpanOf(dev))
            : new ConnectStmt(kind, target, opts, SpanOf(c));
    }

    private OptionStmt BuildOption(P.OptionStmtContext c)
    {
        var ids = c.ID();
        var key = ids[0];
        if (c.literal() is { } lit)
        {
            var e = BuildLiteral(lit);
            return new OptionStmt(key.GetText(), SpanOf(key), null, e, SpanOf(lit), SpanOf(c));
        }
        var v = ids[1];
        return new OptionStmt(key.GetText(), SpanOf(key), v.GetText(), null, SpanOf(v), SpanOf(c));
    }

    private WaitStmt BuildWait(P.WaitStmtContext c)
    {
        var exprs = c.expr();
        Expr cond = BuildExpr(exprs[0]);
        Expr? holdFor = null, every = null, timeout = null;
        // 依關鍵字位置判斷 for / every / timeout 對應的 expr
        int idx = 1;
        for (int i = 0; i < c.ChildCount; i++)
        {
            if (c.GetChild(i) is ITerminalNode t)
            {
                if (t.GetText() == "for") holdFor = BuildExpr(exprs[idx++]);
                else if (t.GetText() == "every") every = BuildExpr(exprs[idx++]);
                else if (t.GetText() == "timeout") timeout = BuildExpr(exprs[idx++]);
            }
        }
        var fail = c.failStmt() is { } f ? BuildFail(f) : null;
        return new WaitStmt(cond, holdFor, every, timeout, fail, SpanOf(c));
    }

    private FailStmt BuildFail(P.FailStmtContext c) =>
        new(c.STRING() is { } s ? BuildString(s.Symbol) : null, SpanOf(c));

    private IfStmt BuildIf(P.IfStmtContext c)
    {
        var branches = new List<IfBranch>();
        Block? elseBlock = null;
        var cur = c;
        while (true)
        {
            branches.Add(new IfBranch(BuildExpr(cur.expr()), BuildBlock(cur.block(0)), SpanOf(cur)));
            if (cur.ifStmt() is { } next) { cur = next; continue; }
            if (cur.block().Length > 1) elseBlock = BuildBlock(cur.block(1));
            break;
        }
        return new IfStmt(branches, elseBlock, SpanOf(c));
    }

    private TryStmt BuildTry(P.TryStmtContext c)
    {
        var catches = c.catchClause().Select(cc => new CatchClause(
            cc.errorKind().Select(k => new CatchKindRef(k.GetText(), AstExtensions.ParseErrorKind(k.GetText()), SpanOf(k))).ToList(),
            BuildBlock(cc.block()),
            SpanOf(cc))).ToList();
        return new TryStmt(BuildBlock(c.block()), catches, SpanOf(c));
    }

    // ───────────── expressions ─────────────

    public Expr BuildExpr(P.ExprContext ctx)
    {
        var span = SpanOf(ctx);
        switch (ctx)
        {
            case P.ParenContext p: return BuildExpr(p.expr());
            case P.ReadContext r: return BuildRegRef(r.regRef());
            case P.ArrayContext a: return new ArrayExpr(a.expr().Select(BuildExpr).ToList(), span);
            case P.LitContext l: return BuildLiteral(l.literal());
            case P.VarContext v: return new VarExpr(v.ID().GetText(), span);
            case P.CallEContext c: return BuildCall(c.call());
            case P.ElapsedContext: return new ElapsedExpr(span);
            case P.UnaryContext u:
                return new UnaryExpr(u.op.Text == "-" ? UnaryOp.Negate : UnaryOp.BitNot, BuildExpr(u.expr()), span);
            case P.NotContext n: return new UnaryExpr(UnaryOp.Not, BuildExpr(n.expr()), span);
            case P.MulContext m: return Bin(m.op.Text switch { "*" => BinaryOp.Mul, "/" => BinaryOp.Div, _ => BinaryOp.Mod }, m.expr(0), m.expr(1), span);
            case P.AddContext a: return Bin(a.op.Text == "+" ? BinaryOp.Add : BinaryOp.Sub, a.expr(0), a.expr(1), span);
            case P.ShiftContext s: return Bin(s.op.Text == "<<" ? BinaryOp.Shl : BinaryOp.Shr, s.expr(0), s.expr(1), span);
            case P.BitAndContext b: return Bin(BinaryOp.BitAnd, b.expr(0), b.expr(1), span);
            case P.BitOrContext b: return Bin(BinaryOp.BitOr, b.expr(0), b.expr(1), span);
            case P.CmpContext c:
                return Bin(c.op.Text switch
                {
                    "==" => BinaryOp.Eq, "!=" => BinaryOp.Ne, "<" => BinaryOp.Lt,
                    "<=" => BinaryOp.Le, ">" => BinaryOp.Gt, _ => BinaryOp.Ge,
                }, c.expr(0), c.expr(1), span);
            case P.AndContext a: return Bin(BinaryOp.And, a.expr(0), a.expr(1), span);
            case P.OrContext o: return Bin(BinaryOp.Or, o.expr(0), o.expr(1), span);
            default: throw new InvalidOperationException($"未處理的運算式 {ctx.GetType().Name}");
        }
    }

    private CallExpr BuildCall(P.CallContext c) =>
        new(c.name.Text, SpanOf(c.name), c.expr().Select(BuildExpr).ToList(), SpanOf(c));

    private BinaryExpr Bin(BinaryOp op, P.ExprContext l, P.ExprContext r, SourceSpan span) =>
        new(op, BuildExpr(l), BuildExpr(r), span);

    private RegRef BuildRegRef(P.RegRefContext c)
    {
        var space = c.space.Text switch
        {
            "coil" => AddressSpace.Coil,
            "di" => AddressSpace.DiscreteInput,
            "ir" => AddressSpace.InputRegister,
            _ => AddressSpace.HoldingRegister,
        };
        var exprs = c.expr();
        var index = BuildExpr(exprs[0]);
        var end = exprs.Length > 1 ? BuildExpr(exprs[1]) : null;
        int? bit = null;
        SourceSpan? bitSpan = null;
        if (c.INT() is { } bitTok)
        {
            bitSpan = SpanOf(bitTok);
            bit = int.TryParse(bitTok.GetText(), NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : int.MaxValue;
        }
        DataType? type = c.dtype() is { } d
            ? d.GetText() switch
            {
                "u16" => DataType.U16, "i16" => DataType.I16, "u32" => DataType.U32,
                "i32" => DataType.I32, "f32" => DataType.F32, "ascii" => DataType.Ascii, _ => DataType.F64,
            }
            : null;
        return new RegRef(space, index, end, bit, bitSpan, type, SpanOf(c),
            c.device?.Text, c.device is { } dev ? SpanOf(dev) : null);
    }

    private Expr BuildLiteral(P.LiteralContext l)
    {
        var span = SpanOf(l);
        var tok = l.Start;
        var text = tok.Text;
        switch (tok.Type)
        {
            case P.INT:
                if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
                    return new IntLiteral(i, span);
                Error($"整數 {text} 超出 64-bit 範圍", span);
                return new IntLiteral(0, span);
            case P.HEX:
                if (long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h) && h >= 0)
                    return new IntLiteral(h, span);
                Error($"十六進位數 {text} 超出 64-bit 範圍", span);
                return new IntLiteral(0, span);
            case P.FLOAT:
                return new FloatLiteral(double.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture), span);
            case P.DURATION:
                return BuildDuration(text, span);
            case P.STRING:
                return BuildString(tok);
        }
        return text switch
        {
            "ON" or "true" => new BoolLiteral(true, span),
            _ => new BoolLiteral(false, span),
        };
    }

    private DurationLiteral BuildDuration(string text, SourceSpan span)
    {
        string unit = text.EndsWith("ms") ? "ms" : text[^1..];
        var digits = text[..^unit.Length];
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            Error($"時間 {text} 超出範圍", span);
            return new DurationLiteral(TimeSpan.Zero, span);
        }
        try
        {
            var ts = unit switch
            {
                "ms" => TimeSpan.FromMilliseconds(checked((double)n)),
                "s" => TimeSpan.FromSeconds(n),
                "m" => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromHours(n),
            };
            return new DurationLiteral(ts, span);
        }
        catch (OverflowException)
        {
            Error($"時間 {text} 超出範圍", span);
            return new DurationLiteral(TimeSpan.Zero, span);
        }
    }

    // ───────────── 字串與插值 ─────────────

    /// <summary>
    /// 拆解字串字面值：處理跳脫字元、{{ }}，並以 interpolationExpr 規則二次解析 {expr}。
    /// 二次解析的 lexer 起始行列設為原始位置，因此錯誤會直接帶原始檔的行列。
    /// </summary>
    internal StringLiteral BuildString(IToken tok)
    {
        var raw = tok.Text;                  // 含前後引號
        var line = tok.Line;
        var col0 = tok.Column;               // 0-based，指向開頭引號
        var parts = new List<StringPart>();
        var sb = new StringBuilder();
        int textStart = 1;

        SourceSpan At(int from, int toExclusive) => new(line, col0 + from + 1, line, col0 + toExclusive + 1);

        void FlushText(int endIdx)
        {
            if (sb.Length > 0) parts.Add(new TextPart(sb.ToString(), At(textStart, endIdx)));
            sb.Clear();
        }

        int i = 1;
        int last = raw.Length - 1;           // 結尾引號的位置
        while (i < last)
        {
            char ch = raw[i];
            if (ch == '\\')
            {
                char next = i + 1 < last ? raw[i + 1] : '\0';
                switch (next)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'n': sb.Append('\n'); break;
                    default: Error($"不支援的跳脫字元 '\\{next}'（只支援 \\\" \\\\ \\n）", At(i, i + 2)); break;
                }
                i += 2;
                continue;
            }
            if (ch == '{')
            {
                if (i + 1 < last && raw[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
                int close = raw.IndexOf('}', i + 1);
                if (close < 0 || close >= last)
                {
                    Error("字串插值缺少 '}'（大括號本身請寫 {{）", At(i, i + 1));
                    i++;
                    continue;
                }
                FlushText(i);
                var exprText = raw.Substring(i + 1, close - i - 1);
                var exprSpan = At(i, close + 1);
                if (string.IsNullOrWhiteSpace(exprText))
                    Error("字串插值 {} 內沒有運算式", exprSpan);
                else if (ParseInterpolation(exprText, line, col0 + i + 1) is { } e)
                    parts.Add(new ExprPart(e, exprSpan));
                i = close + 1;
                textStart = i;
                continue;
            }
            if (ch == '}')
            {
                if (i + 1 < last && raw[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
                Error("未配對的 '}'（大括號本身請寫 }}）", At(i, i + 1));
                i++;
                continue;
            }
            sb.Append(ch);
            i++;
        }
        FlushText(last);
        return new StringLiteral(parts, SpanOf(tok));
    }

    private Expr? ParseInterpolation(string text, int line, int column0)
    {
        var before = _diagnostics.Count;
        var lexer = new ModScriptLexer(new AntlrInputStream(text)) { Line = line, Column = column0 };
        var listener = new DiagnosticErrorListener(_diagnostics);
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(listener);
        var parser = new ModScriptParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(listener);
        var tree = parser.interpolationExpr();
        if (_diagnostics.Count > before) return null;
        return BuildExpr(tree.expr());
    }
}
