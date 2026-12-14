using ModScript.Language.Ast;

namespace ModScript.Language;

/// <summary>
/// 一支 script 的副程式表（D-051）：最上層的 sub、每個 sub 的裝置參數、呼叫關係。
/// Analyzer 與 Interpreter 共用，裝置參數的判定才會一致。
/// </summary>
public sealed class SubTable
{
    private readonly Dictionary<string, SubDecl> _subs = new();
    private readonly Dictionary<SubDecl, bool[]> _deviceParams = new();
    private readonly Dictionary<SubDecl, List<CallExpr>> _calls = new();

    private SubTable() { }

    /// <summary>最上層的 sub，同名時保留第一個（重複定義由 Analyzer 回報 MS1120）。</summary>
    public IReadOnlyDictionary<string, SubDecl> Subs => _subs;

    public SubDecl? Find(string name) => _subs.GetValueOrDefault(name);

    /// <summary>第 <paramref name="index"/> 個參數是不是裝置參數（在本體內當成前綴使用）。</summary>
    public bool IsDeviceParam(SubDecl sub, int index) =>
        _deviceParams.TryGetValue(sub, out var d) && index >= 0 && index < d.Length && d[index];

    public bool IsDeviceParam(SubDecl sub, string name)
    {
        for (int i = 0; i < sub.Params.Count; i++)
            if (sub.Params[i].Name == name) return IsDeviceParam(sub, i);
        return false;
    }

    /// <summary>本體內所有的呼叫（含巢狀區塊、運算式內不合法的呼叫）。</summary>
    public IReadOnlyList<CallExpr> CallsIn(SubDecl sub) => _calls.TryGetValue(sub, out var c) ? c : [];

    /// <summary>有沒有任何 return 帶值。</summary>
    public static bool ReturnsValue(SubDecl sub) => Returns(sub.Body.Statements).Any(r => r.Value is not null);

    /// <summary>本體內的 return（不含巢狀 sub）。</summary>
    public static IEnumerable<ReturnStmt> Returns(IEnumerable<Stmt> stmts) =>
        Walk(stmts).OfType<ReturnStmt>();

    /// <summary>從 <paramref name="sub"/> 直接或間接呼叫得到的 sub（含自己，若有遞迴）。</summary>
    public IReadOnlySet<SubDecl> Reachable(SubDecl sub)
    {
        var seen = new HashSet<SubDecl>();
        var stack = new Stack<SubDecl>();
        foreach (var c in CallsIn(sub)) if (Find(c.Name) is { } t) stack.Push(t);
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            if (!seen.Add(s)) continue;
            foreach (var c in CallsIn(s)) if (Find(c.Name) is { } t) stack.Push(t);
        }
        return seen;
    }

    public static SubTable Build(ScriptNode script)
    {
        var t = new SubTable();
        foreach (var s in script.Body.OfType<SubDecl>())
            t._subs.TryAdd(s.Name, s);

        foreach (var s in t._subs.Values)
        {
            t._calls[s] = Walk(s.Body.Statements).SelectMany(CallsOf).ToList();
            var names = s.Params.Select(p => p.Name).ToList();
            t._deviceParams[s] = s.Params
                .Select(p => Walk(s.Body.Statements).SelectMany(RegRefsOf).Any(r => r.Device == p.Name))
                .ToArray();
        }

        // 原樣傳給另一個 sub 的裝置參數，也是裝置參數（固定點）
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var s in t._subs.Values)
            {
                var dev = t._deviceParams[s];
                foreach (var call in t._calls[s])
                {
                    if (t.Find(call.Name) is not { } callee) continue;
                    for (int i = 0; i < call.Args.Count && i < callee.Params.Count; i++)
                    {
                        if (call.Args[i] is not VarExpr v || !t.IsDeviceParam(callee, i)) continue;
                        var idx = IndexOf(s, v.Name);
                        if (idx >= 0 && !dev[idx]) { dev[idx] = true; changed = true; }
                    }
                }
            }
        }
        return t;
    }

    private static int IndexOf(SubDecl s, string name)
    {
        for (int i = 0; i < s.Params.Count; i++) if (s.Params[i].Name == name) return i;
        return -1;
    }

    // ───────────── 走訪 ─────────────

    /// <summary>陳述句（含巢狀區塊，不進入巢狀 sub 的本體），依原始碼順序。</summary>
    public static IEnumerable<Stmt> Walk(IEnumerable<Stmt> stmts)
    {
        foreach (var s in stmts)
        {
            yield return s;
            foreach (var c in Walk(Children(s))) yield return c;
        }
    }

    /// <summary>複合陳述句的子陳述句（sub 的本體不算）。</summary>
    public static IEnumerable<Stmt> Children(Stmt s) => s switch
    {
        IfStmt i => i.Branches.SelectMany(b => b.Body.Statements).Concat(i.Else?.Statements ?? []),
        RepeatStmt r => r.Body.Statements,
        WhileStmt w => w.Body.Statements,
        LoopStmt l => l.Body.Statements,
        TryStmt t => t.Body.Statements.Concat(t.Catches.SelectMany(c => c.Body.Statements)),
        _ => [],
    };

    /// <summary>陳述句本身（不含子陳述句）的運算式。</summary>
    public static IEnumerable<Expr> ExprsOf(Stmt s) => s switch
    {
        ConnectStmt c => c.Options.Where(o => o.Literal is not null).Select(o => o.Literal!).Prepend(c.Target),
        UnitStmt u => [u.Value],
        WriteStmt w => [w.Target, w.Value],
        LetStmt l => [l.Value],
        WaitStmt w => new[] { w.Condition, w.HoldFor, w.Every, w.Timeout, w.ElseFail?.Message }.OfType<Expr>(),
        DelayStmt d => [d.Duration],
        ExpectStmt e => new[] { e.Condition, e.ElseFail?.Message }.OfType<Expr>(),
        FailStmt f => f.Message is { } m ? [m] : [],
        LogStmt l => [l.Message],
        IfStmt i => i.Branches.Select(b => b.Condition),
        RepeatStmt r => [r.Count],
        WhileStmt w => w.Timeout is { } t ? [w.Condition, t] : [w.Condition],
        CallStmt c => [c.Call],
        ReturnStmt r => r.Value is { } v ? [v] : [],
        _ => [],
    };

    /// <summary>運算式本身與所有子運算式。</summary>
    public static IEnumerable<Expr> Descendants(Expr e)
    {
        yield return e;
        IEnumerable<Expr> children = e switch
        {
            RegRef r => r.RangeEnd is { } end ? [r.Index, end] : [r.Index],
            ArrayExpr a => a.Items,
            UnaryExpr u => [u.Operand],
            BinaryExpr b => [b.Left, b.Right],
            StringLiteral s => s.Parts.OfType<ExprPart>().Select(p => p.Expr),
            CallExpr c => c.Args,
            _ => [],
        };
        foreach (var c in children)
            foreach (var d in Descendants(c)) yield return d;
    }

    private static IEnumerable<CallExpr> CallsOf(Stmt s) => ExprsOf(s).SelectMany(Descendants).OfType<CallExpr>();

    private static IEnumerable<RegRef> RegRefsOf(Stmt s) => ExprsOf(s).SelectMany(Descendants).OfType<RegRef>();
}
