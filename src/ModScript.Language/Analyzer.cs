using ModScript.Language.Ast;

namespace ModScript.Language;

/// <summary>靜態檢查（SPEC 第 7 節）。依原始碼順序走訪 AST。</summary>
public sealed class Analyzer
{
    public const int MaxReadBits = 2000;
    public const int MaxReadRegisters = 125;
    public const int MaxWriteCoils = 1968;
    public const int MaxWriteRegisters = 123;

    private static readonly Dictionary<string, string[]> OptionValues = new()
    {
        ["byteorder"] = ["ABCD", "CDAB", "BADC", "DCBA"],
        ["addressing"] = ["zero_based", "one_based"],
        ["write_mode"] = ["auto", "fc16"],
        ["ascii_order"] = ["AB", "BA"],
    };

    /// <summary>catch 區塊內的唯讀錯誤變數（D-044）。</summary>
    public static readonly IReadOnlyList<(string Name, StaticType Type)> ErrorVariables =
    [
        ("error_kind", StaticType.String),
        ("error_code", StaticType.String),
        ("error_message", StaticType.String),
        ("error_line", StaticType.Int),
        ("error_device", StaticType.String),   // D-049
    ];

    private sealed class VarInfo
    {
        public required string Name;
        public required SourceSpan DeclSpan;
        public bool Used;
        public StaticType Type;
        public bool ReadOnly;
        /// <summary>副程式的裝置參數（D-051）：只能當前綴或傳給另一個副程式的裝置參數。</summary>
        public bool IsDevice;
    }

    /// <summary>全域常數（D-055）。值算不出來時 Value 為 null。</summary>
    private sealed class ConstInfo
    {
        public required ConstDecl Decl;
        public object? Value;
        public StaticType Type;
        public bool Used;
    }

    private readonly List<Diagnostic> _diags = new();
    /// <summary>最上層的 const，依原始碼順序（D-055）。整個檔案都看得到。</summary>
    private readonly Dictionary<string, ConstInfo> _consts = new();
    private readonly List<Dictionary<string, VarInfo>> _scopes = new();
    /// <summary>依原始碼順序已經 connect 過的裝置；預設裝置為 ""（D-049）。</summary>
    private readonly HashSet<string> _connected = new();
    /// <summary>整個檔案中以 connect … as 宣告的裝置名稱。</summary>
    private readonly HashSet<string> _declaredDevices = new();
    /// <summary>整個檔案中的變數名稱（let、repeat … as），用來檢查與裝置同名。</summary>
    private readonly HashSet<string> _allVariables = new();
    private bool _hasDefaultConnect;
    private bool _oneBased;
    private int _loopDepth;
    private int _catchDepth;
    private bool _inFinally;
    private SubTable _subs = null!;
    /// <summary>正在檢查本體的副程式；主程式與 finally 為 null（D-051）。</summary>
    private SubDecl? _currentSub;
    private readonly Dictionary<SubDecl, bool> _subBlocking = new();
    /// <summary>
    /// 每個副程式被呼叫時的 addressing（true 為 one_based）：主程式與 finally 的呼叫（含間接呼叫）。
    /// option 是依執行順序生效的，副程式本體的常數位址要在每一種情況下都合法。
    /// </summary>
    private readonly Dictionary<SubDecl, HashSet<bool>> _subAddressing = new();
    /// <summary>檢查副程式本體時用的 addressing；主程式為 null（用 _oneBased）。</summary>
    private HashSet<bool>? _currentAddressing;

    public static IReadOnlyList<Diagnostic> Analyze(ScriptNode script)
    {
        var a = new Analyzer();
        a.Run(script);
        return a._diags.OrderBy(d => d.Span.StartLine).ThenBy(d => d.Span.StartCol).ToList();
    }

    private void Run(ScriptNode script)
    {
        _subs = SubTable.Build(script);
        var all = AllStatements(script).ToList();
        var connects = all.OfType<ConnectStmt>().ToList();
        foreach (var c in connects)
        {
            if (c.Device is { } d) _declaredDevices.Add(d);
            else _hasDefaultConnect = true;
        }
        foreach (var s in all)
        {
            if (s is LetStmt { IsAssignment: false } l) _allVariables.Add(l.Name);
            else if (s is RepeatStmt { IndexName: { } idx }) _allVariables.Add(idx);
        }
        CheckSharedLinks(connects);
        CollectConsts(script);
        CheckSubDecls(script, all);

        PushScope();
        var declAddressing = new Dictionary<SubDecl, bool>();
        foreach (var s in script.Body)
        {
            if (s is SubDecl d) declAddressing.TryAdd(d, _oneBased);   // 沒有被呼叫的 sub 用宣告位置的 addressing
            else if (s is ConstDecl) continue;   // 最上層的 const 已在 CollectConsts 檢查
            else CheckStmt(s);   // 最上層的 sub 在下面另外檢查本體
        }
        if (script.Finally is { } f)
        {
            _inFinally = true;
            BlockScoped(f.Body);
            _inFinally = false;
        }
        PopScope();

        foreach (var sub in _subs.Subs.Values)
        {
            _currentAddressing = _subAddressing.TryGetValue(sub, out var modes) ? modes
                : [declAddressing.TryGetValue(sub, out var m) ? m : _oneBased];
            CheckSubBody(sub);
        }
        _currentAddressing = null;
        CheckFinallyCalls(script);

        foreach (var c in _consts.Values.Where(c => !c.Used && c.Value is not null))   // 值已經報錯的不再報未使用
            Warn(DiagnosticCodes.UnusedVariable, $"常數 '{c.Decl.Name}' 宣告了但沒有使用", c.Decl.NameSpan);
    }

    // ───────────── 常數（D-055） ─────────────

    /// <summary>最上層的 const：名稱、值必須是常數運算式，並依序算出值。</summary>
    private void CollectConsts(ScriptNode script)
    {
        var decls = script.Body.OfType<ConstDecl>().ToList();
        var allNames = decls.Select(c => c.Name).ToHashSet();
        _laterConstRefs.Clear();
        foreach (var c in decls)
        {
            string? conflict =
                _consts.TryGetValue(c.Name, out var prev) ? $"常數 '{c.Name}' 重複宣告（第 {prev.Decl.Span.StartLine} 行已經宣告）"
                : _declaredDevices.Contains(c.Name) ? $"常數 '{c.Name}' 和裝置同名；常數、裝置、副程式與變數共用同一個命名空間"
                : _subs.Find(c.Name) is not null ? $"常數 '{c.Name}' 和副程式同名；常數、裝置、副程式與變數共用同一個命名空間"
                : ErrorVariables.Any(v => v.Name == c.Name) ? $"'{c.Name}' 是 catch 的錯誤變數，不能當常數名稱"
                : null;
            if (conflict is not null)
            {
                Error(DiagnosticCodes.InvalidConst, conflict, c.NameSpan);
                continue;
            }

            var info = new ConstInfo { Decl = c, Type = StaticType.Unknown };
            if (ConstProblem(c, allNames) is { } problem)
                Error(DiagnosticCodes.InvalidConst, problem.Message, problem.Span);
            else if (ConstEval.Evaluate(c.Value, ConstValue) is { } value)
                (info.Value, info.Type) = (value, TypeOfValue(value));
            else
                Error(DiagnosticCodes.InvalidConst, $"常數 '{c.Name}' 的值算不出來（型別不符、整數溢位或除以 0）", c.Value.Span);
            _consts[c.Name] = info;
        }
        // 被前面的常數（錯誤地）引用的常數不再另外報未使用
        foreach (var name in _laterConstRefs)
            if (_consts.TryGetValue(name, out var referenced)) referenced.Used = true;
    }

    private readonly HashSet<string> _laterConstRefs = new();

    /// <summary>const 的值裡不能出現的東西：讀位址、變數、elapsed、呼叫、插值、後面才宣告的常數。</summary>
    private (string Message, SourceSpan Span)? ConstProblem(ConstDecl c, HashSet<string> allConstNames)
    {
        foreach (var e in SubTable.Descendants(c.Value))
        {
            switch (e)
            {
                case RegRef r:
                    return ($"常數的值不能讀取位址（{r.Display}）；要用讀到的值請用 let", r.Span);
                case ElapsedExpr:
                    return ("常數的值不能用 elapsed（執行時才知道）；請用 let", e.Span);
                case CallExpr call:
                    return ("常數的值不能呼叫副程式；請用 let", call.Span);
                case StringLiteral s when s.PlainText is null:
                    return ("常數的字串不能有插值；請直接寫出文字", s.Span);
                case VarExpr v when _consts.TryGetValue(v.Name, out var earlier):
                    earlier.Used = true;
                    break;
                case VarExpr v when allConstNames.Contains(v.Name):
                    _laterConstRefs.Add(v.Name);
                    return (v.Name == c.Name
                        ? $"常數 '{v.Name}' 的值不能用到自己"
                        : $"常數 '{v.Name}' 在後面才宣告；常數的值只能用前面已宣告的常數", v.Span);
                case VarExpr v:
                    return (_allVariables.Contains(v.Name)
                        ? $"常數的值不能用變數 '{v.Name}'；請用 let"
                        : $"未定義的名稱 '{v.Name}'", v.Span);
            }
        }
        return null;
    }

    private static StaticType TypeOfValue(object v) => v switch
    {
        long => StaticType.Int,
        double => StaticType.Float,
        bool => StaticType.Bool,
        TimeSpan => StaticType.Duration,
        string => StaticType.String,
        object[] => StaticType.Array,
        _ => StaticType.Unknown,
    };

    /// <summary>名稱在這裡是常數：沒有同名的區域變數或參數（D-055）。</summary>
    private ConstInfo? ConstOf(string name) => Lookup(name) is null && _consts.TryGetValue(name, out var c) ? c : null;

    /// <summary>給 ConstEval 用：常數的值；不是常數或值算不出來時為 null。</summary>
    private object? ConstValue(string name) => ConstOf(name)?.Value;

    /// <summary>常數折疊（含常數）。</summary>
    private object? Fold(Expr e) => ConstEval.Evaluate(e, ConstValue);

    // ───────────── helpers ─────────────

    private void Error(string code, string msg, SourceSpan span) => _diags.Add(new Diagnostic(Severity.Error, code, msg, span));
    private void Warn(string code, string msg, SourceSpan span) => _diags.Add(new Diagnostic(Severity.Warning, code, msg, span));

    private void PushScope() => _scopes.Add(new Dictionary<string, VarInfo>());

    private void PopScope()
    {
        var scope = _scopes[^1];
        _scopes.RemoveAt(_scopes.Count - 1);
        foreach (var v in scope.Values.Where(v => !v.Used))
            Warn(DiagnosticCodes.UnusedVariable, $"變數 '{v.Name}' 宣告了但沒有使用", v.DeclSpan);
    }

    private VarInfo? Lookup(string name)
    {
        for (int i = _scopes.Count - 1; i >= 0; i--)
            if (_scopes[i].TryGetValue(name, out var v)) return v;
        return null;
    }

    private void Declare(string name, SourceSpan span, StaticType type)
    {
        if (Lookup(name) is { } existing)
        {
            if (existing.Type != type) existing.Type = StaticType.Unknown;
            return;
        }
        _scopes[^1][name] = new VarInfo { Name = name, DeclSpan = span, Type = type };
    }

    private void BlockScoped(Block b, Action? declareInScope = null)
    {
        PushScope();
        declareInScope?.Invoke();
        foreach (var s in b.Statements) CheckStmt(s);
        PopScope();
    }

    private void RequireDuration(Expr e, string what)
    {
        var t = TypeOf(e);
        if (t != StaticType.Unknown && t != StaticType.Duration)
            Error(DiagnosticCodes.NotDuration, $"{what} 必須是時間（例如 500ms、5s），這裡是 {Describe(t)}", e.Span);
    }

    /// <summary>把時間寫成字面值的樣子（5s、1500ms）。</summary>
    private static string Format(TimeSpan t) =>
        t.Ticks % TimeSpan.TicksPerHour == 0 && t != TimeSpan.Zero ? $"{t.Ticks / TimeSpan.TicksPerHour}h"
        : t.Ticks % TimeSpan.TicksPerMinute == 0 && t != TimeSpan.Zero ? $"{t.Ticks / TimeSpan.TicksPerMinute}m"
        : t.Ticks % TimeSpan.TicksPerSecond == 0 && t != TimeSpan.Zero ? $"{t.Ticks / TimeSpan.TicksPerSecond}s"
        : $"{t.TotalMilliseconds:0.###}ms";

    private static string Describe(StaticType t) => t switch
    {
        StaticType.Int => "整數", StaticType.Float => "浮點數", StaticType.Bool => "布林",
        StaticType.String => "字串", StaticType.Array => "陣列", StaticType.Duration => "時間", _ => "未知型別",
    };

    // ───────────── statements ─────────────

    private void CheckStmt(Stmt s)
    {
        switch (s)
        {
            case ConnectStmt c:
                NotInSub("connect", c.Span);
                Connect(c);
                break;
            case UnitStmt u:
                NotInSub("unit", u.Span);
                CheckExpr(u.Value);
                if (!_hasDefaultConnect && _declaredDevices.Count > 0)
                    Error(DiagnosticCodes.NoDefaultDevice,
                        "unit 只作用在預設裝置（沒有 as 的 connect），但這個檔案的 connect 都有名稱；有名稱的裝置請在 connect 寫 unit", u.Span);
                break;
            case OptionStmt o:
                NotInSub("option", o.Span);
                Option(o);
                break;
            case WriteStmt w:
                CheckExpr(w.Value);
                CheckRegRef(w.Target, isWrite: true);
                break;
            case LetStmt l:
                if (l.Value is CallExpr call) CheckCall(call, needValue: true);
                else CheckExpr(l.Value);
                if (ConstOf(l.Name) is { } constant)
                {
                    constant.Used = true;
                    Error(DiagnosticCodes.AssignToConst,
                        $"'{l.Name}' 是常數（第 {constant.Decl.Span.StartLine} 行），不能{(l.IsAssignment ? "" : "用 let ")}重新指定；要會變的值請換一個變數名稱", l.NameSpan);
                    break;
                }
                if (Lookup(l.Name) is { ReadOnly: true })
                {
                    Error(DiagnosticCodes.AssignToErrorVariable, $"{l.Name} 是 catch 內的唯讀錯誤變數，不能指定", l.NameSpan);
                    break;
                }
                if (Lookup(l.Name) is { IsDevice: true })
                {
                    Error(DiagnosticCodes.InvalidDeviceParam, $"'{l.Name}' 是裝置參數，不能{(l.IsAssignment ? "" : "用 let ")}指定", l.NameSpan);
                    break;
                }
                if (l.IsAssignment && Lookup(l.Name) is null)   // x = …（D-058）：只能指定已宣告的變數
                {
                    Error(DiagnosticCodes.UndeclaredVariable,
                        _currentSub is not null && _allVariables.Contains(l.Name)
                            ? $"變數 '{l.Name}' 尚未宣告；副程式看不到主程式的變數，請用參數傳進來，結果用 return 帶回"
                            : _allVariables.Contains(l.Name)
                                ? $"變數 '{l.Name}' 在這裡看不到：區塊內 let 的變數離開區塊就不見了；要在外面用，先在外層 let {l.Name} = …"
                                : $"變數 '{l.Name}' 尚未宣告；第一次指定請用 let {l.Name} = …", l.NameSpan);
                    break;
                }
                Declare(l.Name, l.NameSpan, TypeOf(l.Value));
                break;
            case WaitStmt w:
                CheckExpr(w.Condition);
                if (w.HoldFor is { } hf) { CheckExpr(hf); RequireDuration(hf, "for"); }
                if (w.Every is { } ev) { CheckExpr(ev); RequireDuration(ev, "every"); }
                if (w.Timeout is { } to) { CheckExpr(to); RequireDuration(to, "timeout"); }
                if (w.HoldFor is { } hold && w.Timeout is { } limit
                    && Fold(hold) is TimeSpan holdT && Fold(limit) is TimeSpan limitT && holdT > limitT)
                    Error(DiagnosticCodes.HoldLongerThanTimeout,
                        $"for {Format(holdT)} 比 timeout {Format(limitT)} 長，條件不可能在逾時前持續成立那麼久", hold.Span);
                if (w.ElseFail is { } wf) CheckStmt(wf);
                if (_inFinally && w.Timeout is null)
                    Error(DiagnosticCodes.InvalidInFinally, "finally 內的 wait 必須指定 timeout", w.Span);
                break;
            case DelayStmt d:
                CheckExpr(d.Duration);
                RequireDuration(d.Duration, "delay");
                break;
            case ExpectStmt e:
                CheckExpr(e.Condition);
                if (e.ElseFail is { } ef) CheckStmt(ef);
                break;
            case FailStmt f:
                if (f.Message is { } m) CheckExpr(m);
                break;
            case LogStmt l: CheckExpr(l.Message); break;
            case IfStmt i:
                foreach (var b in i.Branches)
                {
                    CheckExpr(b.Condition);
                    BlockScoped(b.Body);
                }
                if (i.Else is { } eb) BlockScoped(eb);
                break;
            case RepeatStmt r:
                CheckExpr(r.Count);
                CheckLoopBlocking(r.Body, null, r.Span, "repeat");
                _loopDepth++;
                PushScope();
                if (r.IndexName is { } idx && ConstOf(idx) is { } idxConst)
                {
                    idxConst.Used = true;
                    Error(DiagnosticCodes.AssignToConst,
                        $"'{idx}' 是常數（第 {idxConst.Decl.Span.StartLine} 行），不能當 repeat 的計數變數", r.IndexSpan!.Value);
                }
                else if (r.IndexName is { } idx2) Declare(idx2, r.IndexSpan!.Value, StaticType.Int);
                BlockScoped(r.Body);
                PopScope();
                _loopDepth--;
                break;
            case WhileStmt w:
                CheckExpr(w.Condition);
                if (w.Timeout is { } wt) { CheckExpr(wt); RequireDuration(wt, "timeout"); }
                if (_inFinally)
                    Error(DiagnosticCodes.InvalidInFinally, "finally 內不可使用 while", w.Span);
                if (ConstEval.EvaluateTruthiness(w.Condition, ConstValue) == true)
                    Warn(DiagnosticCodes.WhileTrue, "while 條件永遠成立，建議改用 loop { }", w.Condition.Span);
                CheckLoopBlocking(w.Body, w.Condition, w.Span, "while");
                _loopDepth++;
                BlockScoped(w.Body);
                _loopDepth--;
                break;
            case LoopStmt l:
                if (_inFinally)
                    Error(DiagnosticCodes.InvalidInFinally, "finally 內不可使用 loop", l.Span);
                CheckLoopBlocking(l.Body, null, l.Span, "loop");
                _loopDepth++;
                BlockScoped(l.Body);
                _loopDepth--;
                break;
            case BreakStmt b:
                if (_loopDepth == 0)
                    Error(DiagnosticCodes.BreakOutsideLoop, "break 必須在 repeat / while / loop 內", b.Span);
                break;
            case ContinueStmt c:
                if (_loopDepth == 0)
                    Error(DiagnosticCodes.BreakOutsideLoop, "continue 必須在 repeat / while / loop 內", c.Span);
                break;
            case TryStmt t: Try(t); break;
            case RetryStmt r:
                if (_catchDepth == 0)
                    Error(DiagnosticCodes.RetryOutsideCatch, "retry 必須在 catch 區塊內", r.Span);
                else if (_inFinally)
                    Error(DiagnosticCodes.InvalidInFinally, "finally 內不可使用 retry", r.Span);
                break;
            case ConstDecl c:
                // 最上層的 const 不會走到這裡（CollectConsts 另外處理）
                Error(DiagnosticCodes.InvalidConst, "const 只能寫在檔案最上層，不能放在區塊、finally 或 sub 內", c.Span);
                CheckExpr(c.Value);
                break;
            case SubDecl d:
                // 最上層的 sub 不會走到這裡（Run 另外處理）
                Error(DiagnosticCodes.InvalidInSub, "sub 只能寫在檔案最上層，不能放在區塊、finally 或其他 sub 內", d.NameSpan);
                break;
            case CallStmt c: CheckCall(c.Call, needValue: false); break;
            case ReturnStmt r:
                if (_currentSub is null)
                    Error(DiagnosticCodes.InvalidReturn,
                        "return 只能用在副程式（sub）內；要提早結束 script 用 fail，或把主流程包進迴圈用 break", r.Span);
                if (r.Value is { } rv) CheckExpr(rv);
                break;
        }
    }

    // ───────────── 副程式（D-051） ─────────────

    private void NotInSub(string what, SourceSpan span)
    {
        if (_currentSub is not null)
            Error(DiagnosticCodes.InvalidInSub,
                $"副程式內不可使用 {what}（會影響副程式外的狀態）；請寫在主程式", span);
    }

    /// <summary>名稱、參數、遞迴、沒有被呼叫的 sub。</summary>
    private void CheckSubDecls(ScriptNode script, List<Stmt> all)
    {
        var seen = new Dictionary<string, SubDecl>();
        foreach (var s in script.Body.OfType<SubDecl>())
        {
            if (!seen.TryAdd(s.Name, s))
                Error(DiagnosticCodes.InvalidSubName, $"副程式 '{s.Name}' 重複定義（第 {seen[s.Name].Span.StartLine} 行已經定義）", s.NameSpan);
            else if (_declaredDevices.Contains(s.Name))
                Error(DiagnosticCodes.InvalidSubName, $"副程式 '{s.Name}' 和裝置同名；副程式、裝置與變數共用同一個命名空間", s.NameSpan);
            else if (_allVariables.Contains(s.Name))
                Error(DiagnosticCodes.InvalidSubName, $"副程式 '{s.Name}' 和變數同名；副程式、裝置與變數共用同一個命名空間", s.NameSpan);
            else if (ErrorVariables.Any(v => v.Name == s.Name))
                Error(DiagnosticCodes.InvalidSubName, $"'{s.Name}' 是 catch 的錯誤變數，不能當副程式名稱", s.NameSpan);

            var names = new HashSet<string>();
            foreach (var p in s.Params)
            {
                if (!names.Add(p.Name))
                    Error(DiagnosticCodes.InvalidSubName, $"參數 '{p.Name}' 重複", p.Span);
                else if (_declaredDevices.Contains(p.Name))
                    Error(DiagnosticCodes.InvalidSubName, $"參數 '{p.Name}' 和裝置同名；請換一個名稱（例如 dev）", p.Span);
                else if (_subs.Find(p.Name) is not null)
                    Error(DiagnosticCodes.InvalidSubName, $"參數 '{p.Name}' 和副程式同名", p.Span);
                else if (_consts.ContainsKey(p.Name))
                    Error(DiagnosticCodes.InvalidSubName, $"參數 '{p.Name}' 和常數同名；副程式看得到常數，請換一個參數名稱", p.Span);
                else if (ErrorVariables.Any(v => v.Name == p.Name))
                    Error(DiagnosticCodes.InvalidSubName, $"'{p.Name}' 是 catch 的錯誤變數，不能當參數名稱", p.Span);
            }
        }

        foreach (var sub in _subs.Subs.Values)
        {
            foreach (var call in _subs.CallsIn(sub))
            {
                if (_subs.Find(call.Name) is not { } callee) continue;
                if (callee == sub)
                    Error(DiagnosticCodes.RecursiveCall, $"副程式 '{sub.Name}' 呼叫自己；不允許遞迴", call.Span);
                else if (_subs.Reachable(callee).Contains(sub))
                    Error(DiagnosticCodes.RecursiveCall, $"遞迴呼叫：'{callee.Name}' 會再呼叫回 '{sub.Name}'；不允許遞迴", call.Span);
            }
        }

        // 會執行的副程式：主程式或 finally 呼叫的，加上它們間接呼叫的（只被沒有使用的 sub 呼叫的也算沒有使用）
        static IEnumerable<string> CallNames(IEnumerable<Stmt> stmts) =>
            SubTable.Walk(stmts).SelectMany(SubTable.ExprsOf).SelectMany(SubTable.Descendants).OfType<CallExpr>().Select(c => c.Name);
        var used = new HashSet<SubDecl>();
        foreach (var name in CallNames(script.Body).Concat(CallNames(script.Finally?.Body.Statements ?? [])))
            if (_subs.Find(name) is { } root && used.Add(root))
                used.UnionWith(_subs.Reachable(root));
        var calledAnywhere = all.SelectMany(SubTable.ExprsOf).SelectMany(SubTable.Descendants).OfType<CallExpr>()
            .Select(c => c.Name).ToHashSet();
        foreach (var sub in _subs.Subs.Values.Where(s => !used.Contains(s)))
            Warn(DiagnosticCodes.UnusedSub,
                calledAnywhere.Contains(sub.Name)
                    ? $"副程式 '{sub.Name}' 只被沒有使用的副程式呼叫，不會執行"
                    : $"副程式 '{sub.Name}' 沒有被呼叫",
                sub.NameSpan);
    }

    private void CheckSubBody(SubDecl sub)
    {
        var saved = (_loopDepth, _catchDepth, _inFinally, Scopes: _scopes.ToList());
        (_loopDepth, _catchDepth, _inFinally) = (0, 0, false);
        _scopes.Clear();
        _currentSub = sub;

        // 本體看不到主程式的變數：參數是最外層的區域變數
        PushScope();
        for (int i = 0; i < sub.Params.Count; i++)
        {
            var p = sub.Params[i];
            if (_scopes[^1].ContainsKey(p.Name)) continue;
            var device = _subs.IsDeviceParam(sub, i);
            _scopes[^1][p.Name] = new VarInfo { Name = p.Name, DeclSpan = p.Span, Type = StaticType.Unknown, Used = device, IsDevice = device };
        }
        BlockScoped(sub.Body);
        PopScope();

        var returns = SubTable.Returns(sub.Body.Statements).ToList();
        if (returns.Any(r => r.Value is not null))
            foreach (var r in returns.Where(r => r.Value is null))
                Error(DiagnosticCodes.InvalidReturn, $"副程式 '{sub.Name}' 的其他 return 有帶值，這個 return 也必須帶值", r.Span);

        _currentSub = null;
        _scopes.Clear();
        _scopes.AddRange(saved.Scopes);
        (_loopDepth, _catchDepth, _inFinally) = (saved._loopDepth, saved._catchDepth, saved._inFinally);
    }

    /// <summary>呼叫：副程式存在、引數數量、裝置引數、需要回傳值時有沒有回傳值。</summary>
    private void CheckCall(CallExpr call, bool needValue)
    {
        if (_subs.Find(call.Name) is not { } sub)
        {
            Error(DiagnosticCodes.InvalidSubName,
                ConstOf(call.Name) is not null ? $"'{call.Name}' 是常數，不是副程式"
                : Lookup(call.Name) is not null || _allVariables.Contains(call.Name)
                    ? $"'{call.Name}' 是變數，不是副程式"
                    : $"未定義的副程式 '{call.Name}'（用 sub {call.Name}(…) {{ }} 定義）",
                call.NameSpan);
            foreach (var a in call.Args)
                if (!(a is VarExpr v && IsDeviceName(v.Name))) CheckExpr(a);
            return;
        }

        if (_currentSub is null)   // 主程式或 finally 的呼叫：這時的 addressing 也適用於間接呼叫到的副程式
            foreach (var s in _subs.Reachable(sub).Append(sub))
            {
                if (!_subAddressing.TryGetValue(s, out var modes)) _subAddressing[s] = modes = new HashSet<bool>();
                modes.Add(_oneBased);
            }

        if (call.Args.Count != sub.Params.Count)
            Error(DiagnosticCodes.InvalidSubName,
                $"副程式 '{sub.Name}' 需要 {sub.Params.Count} 個引數，這裡有 {call.Args.Count} 個", call.Span);

        for (int i = 0; i < call.Args.Count; i++)
        {
            var arg = call.Args[i];
            if (i < sub.Params.Count && _subs.IsDeviceParam(sub, i))
                CheckDeviceArg(arg, sub.Params[i].Name);
            else if (arg is VarExpr v && IsDeviceName(v.Name))
                Error(DiagnosticCodes.InvalidDeviceParam,
                    i < sub.Params.Count
                        ? $"'{v.Name}' 是裝置，不能傳給一般參數 '{sub.Params[i].Name}'（副程式內把參數當成前綴 {sub.Params[i].Name}.hr[…] 使用，才是裝置參數）"
                        : $"'{v.Name}' 是裝置，不能當成值使用",
                    v.Span);
            else CheckExpr(arg);
        }

        if (needValue && !SubTable.ReturnsValue(sub))
            Error(DiagnosticCodes.InvalidReturn, $"副程式 '{sub.Name}' 沒有回傳值（沒有 return 值），不能用在 let 的右邊", call.Span);
    }

    /// <summary>名稱在這裡代表裝置：connect … as 宣告的裝置，或目前副程式的裝置參數。</summary>
    private bool IsDeviceName(string name) => Lookup(name) switch
    {
        { IsDevice: true } => true,
        null => _declaredDevices.Contains(name),
        _ => false,
    };

    private void CheckDeviceArg(Expr arg, string param)
    {
        if (arg is VarExpr v && IsDeviceName(v.Name))
        {
            if (_currentSub is null && Lookup(v.Name) is null && !_connected.Contains(v.Name))
                Error(DiagnosticCodes.ModbusBeforeConnect, $"裝置 {v.Name} 出現在 connect … as {v.Name} 之前", v.Span);
            return;
        }
        Error(DiagnosticCodes.InvalidDeviceParam,
            $"參數 '{param}' 是裝置參數（副程式內當成前綴 {param}.hr[…] 使用），這裡必須傳入 connect … as 宣告的裝置名稱", arg.Span);
    }

    /// <summary>MS1111 間接適用：finally 呼叫的副程式（含間接呼叫）也受 finally 的限制。</summary>
    private void CheckFinallyCalls(ScriptNode script)
    {
        if (script.Finally is not { } fin) return;
        var reported = new HashSet<Stmt>();
        var calls = SubTable.Walk(fin.Body.Statements).SelectMany(SubTable.ExprsOf).SelectMany(SubTable.Descendants).OfType<CallExpr>();
        foreach (var call in calls)
        {
            if (_subs.Find(call.Name) is not { } sub) continue;
            foreach (var s in _subs.Reachable(sub).Append(sub).Distinct())
            {
                foreach (var stmt in SubTable.Walk(s.Body.Statements))
                {
                    var what = stmt switch
                    {
                        LoopStmt => "loop",
                        WhileStmt => "while",
                        WaitStmt { Timeout: null } => "沒有 timeout 的 wait",
                        RetryStmt => "retry",
                        _ => null,
                    };
                    if (what is not null && reported.Add(stmt))
                        Error(DiagnosticCodes.InvalidInFinally,
                            $"副程式 '{s.Name}' 由 finally（第 {call.Span.StartLine} 行）呼叫，裡面不可使用 {what}", stmt.Span);
                }
            }
        }
    }

    // ───────────── try / catch（D-044） ─────────────

    private void Try(TryStmt t)
    {
        BlockScoped(t.Body);

        var seen = new HashSet<ErrorKind>();
        for (int i = 0; i < t.Catches.Count; i++)
        {
            var c = t.Catches[i];
            if (c.CatchesAll && i != t.Catches.Count - 1)
                Error(DiagnosticCodes.InvalidCatchKind, "不指定類別的 catch 會攔截所有錯誤，必須是最後一個", c.Span);
            foreach (var k in c.Kinds)
            {
                if (k.Kind is not { } kind)
                    Error(DiagnosticCodes.InvalidCatchKind,
                        $"未知的錯誤類別 '{k.Name}'（可用：{string.Join(", ", Enum.GetValues<ErrorKind>().Select(e => e.Keyword()))}）", k.Span);
                else if (!seen.Add(kind))
                    Error(DiagnosticCodes.InvalidCatchKind, $"錯誤類別 '{k.Name}' 在這個 try 中重複", k.Span);
            }

            if ((_loopDepth > 0 || RetriesThisTry(c.Body.Statements)) && !c.Body.Statements.Any(HasDelayOrWait))
                Warn(DiagnosticCodes.RetryWithoutDelay,
                    "這個 catch 會重試，但裡面沒有 delay 或 wait；錯誤立即發生時（例如連線被拒）會變成高速重試", c.Span);

            _catchDepth++;
            PushScope();
            foreach (var (name, type) in ErrorVariables)
                _scopes[^1][name] = new VarInfo { Name = name, DeclSpan = c.Span, Type = type, Used = true, ReadOnly = true };
            BlockScoped(c.Body);
            PopScope();
            _catchDepth--;
        }
    }

    /// <summary>陳述句中是否有回到「這個」try 的 retry（巢狀 try 的 catch 內的 retry 屬於那個 try）。</summary>
    private static bool RetriesThisTry(IReadOnlyList<Stmt> stmts) => stmts.Any(s => s switch
    {
        RetryStmt => true,
        IfStmt i => i.Branches.Any(b => RetriesThisTry(b.Body.Statements)) || (i.Else is { } e && RetriesThisTry(e.Statements)),
        RepeatStmt r => RetriesThisTry(r.Body.Statements),
        WhileStmt w => RetriesThisTry(w.Body.Statements),
        LoopStmt l => RetriesThisTry(l.Body.Statements),
        TryStmt t => RetriesThisTry(t.Body.Statements),
        _ => false,
    });

    private static bool HasDelayOrWait(Stmt s) => s switch
    {
        DelayStmt or WaitStmt => true,
        IfStmt i => i.Branches.Any(b => b.Body.Statements.Any(HasDelayOrWait)) || (i.Else?.Statements.Any(HasDelayOrWait) ?? false),
        RepeatStmt r => r.Body.Statements.Any(HasDelayOrWait),
        WhileStmt w => w.Body.Statements.Any(HasDelayOrWait),
        LoopStmt l => l.Body.Statements.Any(HasDelayOrWait),
        TryStmt t => t.Body.Statements.Any(HasDelayOrWait) || t.Catches.Any(c => c.Body.Statements.Any(HasDelayOrWait)),
        _ => false,
    };

    private void Connect(ConnectStmt c)
    {
        CheckExpr(c.Target);
        var allowed = c.Transport == TransportKind.Tcp
            ? new[] { "unit", "timeout" }
            : new[] { "unit", "timeout", "baud", "parity", "stopbits" };
        var seen = new HashSet<string>();
        foreach (var o in c.Options)
        {
            if (!allowed.Contains(o.Key))
            {
                Error(DiagnosticCodes.InvalidConnectOption,
                    $"connect {(c.Transport == TransportKind.Tcp ? "tcp" : "rtu")} 不支援選項 '{o.Key}'（可用：{string.Join(", ", allowed)}）", o.KeySpan);
                continue;
            }
            if (!seen.Add(o.Key))
                Error(DiagnosticCodes.InvalidConnectOption, $"選項 '{o.Key}' 重複", o.KeySpan);

            var value = o.Literal is null ? null : ConstEval.Evaluate(o.Literal);
            switch (o.Key)
            {
                case "unit":
                    if (value is not long u || u is < 1 or > 247)
                        Error(DiagnosticCodes.InvalidConnectOption, "unit 必須是 1–247 的整數", o.Span);
                    break;
                case "timeout":
                    if (value is not TimeSpan)
                        Error(DiagnosticCodes.NotDuration, "timeout 必須是時間（例如 1s）", o.Span);
                    break;
                case "baud":
                    if (value is not long b || b <= 0)
                        Error(DiagnosticCodes.InvalidConnectOption, "baud 必須是正整數", o.Span);
                    break;
                case "parity":
                    if (o.Name is not ("N" or "E" or "O"))
                        Error(DiagnosticCodes.InvalidConnectOption, "parity 必須是 N、E 或 O", o.Span);
                    break;
                case "stopbits":
                    if (value is not (1L or 2L))
                        Error(DiagnosticCodes.InvalidConnectOption, "stopbits 必須是 1 或 2", o.Span);
                    break;
            }
        }
        if (c.Transport == TransportKind.Tcp && c.Target.PlainText is { } t && !TryParseTcpTarget(t, out _, out _))
            Error(DiagnosticCodes.InvalidConnectOption, $"無效的 TCP 位址 \"{t}\"（格式 host 或 host:port）", c.Target.Span);
        if (c.Transport == TransportKind.Rtu && c.Target.PlainText is "")
            Error(DiagnosticCodes.InvalidConnectOption, "RTU 必須指定序列埠名稱（例如 \"COM3\"）", c.Target.Span);
        if (c.Device is { } dev)
        {
            if (_allVariables.Contains(dev))
                Error(DiagnosticCodes.InvalidDeviceName, $"裝置名稱 '{dev}' 和變數同名；裝置與變數共用同一個命名空間", c.DeviceSpan ?? c.Span);
            else if (ErrorVariables.Any(v => v.Name == dev))
                Error(DiagnosticCodes.InvalidDeviceName, $"'{dev}' 是 catch 的錯誤變數，不能當裝置名稱", c.DeviceSpan ?? c.Span);
        }
        _connected.Add(c.Device ?? "");
    }

    // ───────────── 多台裝置（D-049） ─────────────

    /// <summary>整個檔案的陳述句（含巢狀區塊、finally 與副程式本體），依原始碼順序。</summary>
    private static IEnumerable<Stmt> AllStatements(ScriptNode script)
    {
        IEnumerable<Stmt> Walk(IEnumerable<Stmt> stmts)
        {
            foreach (var s in SubTable.Walk(stmts))
            {
                yield return s;
                if (s is SubDecl d)
                    foreach (var c in Walk(d.Body.Statements)) yield return c;
            }
        }
        return Walk(script.Body.Concat(script.Finally?.Body.Statements ?? []));
    }

    /// <summary>
    /// 連線端點的鍵：TCP 為 tcp:主機:port（主機不分大小寫、不做 DNS 解析，省略 port 為 502），
    /// RTU 為 rtu:埠名（不分大小寫）。端點相同的裝置共用同一條連線。TCP 位址無效時回傳 null。
    /// </summary>
    public static string? EndpointKey(TransportKind kind, string target)
    {
        if (kind == TransportKind.Rtu) return "rtu:" + target.Trim().ToUpperInvariant();
        return TryParseTcpTarget(target, out var host, out var port) ? $"tcp:{host.ToLowerInvariant()}:{port}" : null;
    }

    /// <summary>
    /// MS1119：不同裝置的 connect 端點相同（共用連線）時，baud、parity、stopbits、timeout 必須一致。
    /// 只檢查沒有插值、選項都是常數的 connect；同一個裝置重新 connect 換設定是允許的。
    /// </summary>
    private void CheckSharedLinks(List<ConnectStmt> connects)
    {
        var seen = new List<(string Key, string Device, string Settings, ConnectStmt Stmt)>();
        foreach (var c in connects)
        {
            if (c.Target.PlainText is not { } target || EndpointKey(c.Transport, target) is not { } key) continue;
            if (LinkSettings(c) is not { } settings) continue;
            var device = c.Device ?? "";
            var other = seen.FirstOrDefault(s => s.Key == key && s.Device != device && s.Settings != settings);
            if (other.Stmt is not null)
            {
                var who = other.Device == "" ? "預設裝置" : $"裝置 {other.Device}";
                Error(DiagnosticCodes.LinkSettingsMismatch,
                    $"\"{target}\" 和第 {other.Stmt.Span.StartLine} 行的{who}共用同一條連線，設定必須相同（{other.Settings}，這裡是 {settings}）；只有 unit 可以不同",
                    c.Span);
            }
            seen.Add((key, device, settings, c));
        }
    }

    /// <summary>共用連線時必須一致的設定（已套用預設值）；選項不是常數時回傳 null。</summary>
    private static string? LinkSettings(ConnectStmt c)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(1);
        long baud = 9600, stop = 1;
        string parity = "N";
        foreach (var o in c.Options)
        {
            var v = o.Literal is null ? null : ConstEval.Evaluate(o.Literal);
            switch (o.Key)
            {
                case "timeout" when v is TimeSpan t: timeout = t; break;
                case "baud" when v is long b: baud = b; break;
                case "stopbits" when v is long s: stop = s; break;
                case "parity" when o.Name is { } p: parity = p; break;
                case "unit": break;
                default: return null;
            }
        }
        var ms = $"timeout {(long)timeout.TotalMilliseconds}ms";
        return c.Transport == TransportKind.Tcp ? ms : $"baud {baud} parity {parity} stopbits {stop} {ms}";
    }

    /// <summary>解析 "host" 或 "host:port"（預設 502）。</summary>
    public static bool TryParseTcpTarget(string text, out string host, out int port)
    {
        host = text;
        port = 502;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var idx = text.LastIndexOf(':');
        if (idx >= 0 && text.IndexOf(':') == idx)
        {
            host = text[..idx];
            if (!int.TryParse(text[(idx + 1)..], out port) || port is < 1 or > 65535) return false;
        }
        return host.Length > 0;
    }

    private void Option(OptionStmt o)
    {
        if (o.Key == "wait_every")
        {
            if (o.Literal is null || ConstEval.Evaluate(o.Literal) is not TimeSpan)
                Error(DiagnosticCodes.InvalidOption, "option wait_every 的值必須是時間（例如 100ms）", o.ValueSpan);
            return;
        }
        if (!OptionValues.TryGetValue(o.Key, out var values))
        {
            Error(DiagnosticCodes.InvalidOption,
                $"未知的 option '{o.Key}'（可用：byteorder, addressing, write_mode, wait_every, ascii_order）", o.KeySpan);
            return;
        }
        if (o.Name is null || !values.Contains(o.Name))
        {
            Error(DiagnosticCodes.InvalidOption,
                $"option {o.Key} 的值無效（可用：{string.Join(", ", values)}）", o.ValueSpan);
            return;
        }
        if (o.Key == "addressing") _oneBased = o.Name == "one_based";
    }

    // ───────────── expressions ─────────────

    private void CheckExpr(Expr e)
    {
        switch (e)
        {
            case RegRef r: CheckRegRef(r, isWrite: false); break;
            case ArrayExpr a: foreach (var i in a.Items) CheckExpr(i); break;
            case VarExpr v:
                if (Lookup(v.Name) is { IsDevice: true })
                    Error(DiagnosticCodes.InvalidDeviceParam,
                        $"'{v.Name}' 是裝置參數，只能當成前綴（{v.Name}.hr[…]）或傳給另一個副程式的裝置參數", v.Span);
                else if (Lookup(v.Name) is { } info) info.Used = true;
                else if (_consts.TryGetValue(v.Name, out var constant)) constant.Used = true;
                else if (_currentSub is not null && _allVariables.Contains(v.Name))
                    Error(DiagnosticCodes.UndeclaredVariable,
                        $"變數 '{v.Name}' 尚未宣告；副程式看不到主程式的變數，請用參數傳進來", v.Span);
                else Error(DiagnosticCodes.UndeclaredVariable, $"變數 '{v.Name}' 尚未宣告（用 let 宣告）", v.Span);
                break;
            case CallExpr c:
                Error(DiagnosticCodes.CallNotAllowedHere,
                    "呼叫副程式只能單獨寫成一行，或寫在 let 的右邊（let x = f(…)）；要在條件裡用，先 let 再判斷", c.Span);
                CheckCall(c, needValue: false);
                break;
            case UnaryExpr u: CheckExpr(u.Operand); break;
            case BinaryExpr b: CheckExpr(b.Left); CheckExpr(b.Right); break;
            case StringLiteral s:
                foreach (var p in s.Parts.OfType<ExprPart>()) CheckExpr(p.Expr);
                break;
        }
    }

    private void CheckRegRef(RegRef r, bool isWrite)
    {
        CheckExpr(r.Index);
        if (r.RangeEnd is { } re) CheckExpr(re);

        var kw = r.Space.Keyword();
        var op = isWrite ? "寫入" : "讀取";
        if (r.Device is { } devParam && Lookup(devParam) is { IsDevice: true })
        {
            // 副程式的裝置參數（D-051）：呼叫時才綁定
        }
        else if (r.Device is { } dev)
        {
            if (!_declaredDevices.Contains(dev))
                Error(DiagnosticCodes.InvalidDeviceName,
                    _allVariables.Contains(dev)
                        ? $"'{dev}' 是變數，不是裝置（裝置用 connect … as {dev} 宣告）"
                        : $"未定義的裝置 '{dev}'（用 connect … as {dev} 宣告）",
                    r.DeviceSpan ?? r.Span);
            else if (_currentSub is null && !_connected.Contains(dev))   // 副程式內的呼叫時機靜態判斷不了，執行期是 MS3104
                Error(DiagnosticCodes.ModbusBeforeConnect, $"{r.Display} 的 Modbus {op}出現在 connect … as {dev} 之前", r.Span);
        }
        else if (!_hasDefaultConnect && _declaredDevices.Count > 0)
            Error(DiagnosticCodes.NoDefaultDevice,
                $"{kw}[...] 沒有裝置前綴，但這個檔案的 connect 都有名稱，沒有預設裝置（請寫成 {_declaredDevices.Order().First()}.{kw}[...]）", r.Span);
        else if (_currentSub is null && !_connected.Contains(""))
            Error(DiagnosticCodes.ModbusBeforeConnect, $"{kw}[...] 的 Modbus {op}出現在第一個 connect 之前", r.Span);
        if (isWrite && r.Space.IsReadOnly())
            Error(DiagnosticCodes.WriteToReadOnly, $"{kw} 是唯讀空間，不能寫入", r.Span);

        if (r.Space.IsBitSpace())
        {
            if (r.Bit is not null)
                Error(DiagnosticCodes.ModifierOnBitSpace, $"{kw} 不能使用 .bit（只能用在 hr、ir）", r.BitSpan ?? r.Span);
            if (r.Type is not null)
                Error(DiagnosticCodes.ModifierOnBitSpace, $"{kw} 不能使用 :type（只能用在 hr、ir）", r.Span);
        }
        else if (r.Bit is not null)
        {
            if (r.Bit is < 0 or > 15)
                Error(DiagnosticCodes.BitIndexOutOfRange, $"bit 索引 {r.Bit} 不在 0–15", r.BitSpan ?? r.Span);
            if (r.IsRange)
                Error(DiagnosticCodes.InvalidModifierCombination, ".bit 不能和範圍 [a..b] 一起使用", r.BitSpan ?? r.Span);
            if (r.Type is not null)
                Error(DiagnosticCodes.InvalidModifierCombination, ".bit 不能和 :type 一起使用", r.BitSpan ?? r.Span);
        }

        // 常數位址檢查
        var a = ConstEval.EvaluateInt(r.Index, ConstValue);
        var b = r.RangeEnd is null ? a : ConstEval.EvaluateInt(r.RangeEnd, ConstValue);
        // 副程式本體：在每一個呼叫時的 addressing 下都要合法（兩種都有時是 1–65535）
        var oneBased = _currentAddressing?.Contains(true) ?? _oneBased;
        var zeroBased = _currentAddressing?.Contains(false) ?? !_oneBased;
        long min = oneBased ? 1 : 0, max = zeroBased ? 65535 : 65536;
        bool bad = false;
        if (a is { } av && (av < min || av > max))
        {
            Error(DiagnosticCodes.InvalidRange, $"位址 {av} 超出範圍 {min}–{max}", r.Index.Span);
            bad = true;
        }
        if (r.RangeEnd is not null && b is { } bv && (bv < min || bv > max))
        {
            Error(DiagnosticCodes.InvalidRange, $"位址 {bv} 超出範圍 {min}–{max}", r.RangeEnd.Span);
            bad = true;
        }
        if (bad || a is null || b is null) return;

        if (r.IsRange && a > b)
        {
            Error(DiagnosticCodes.InvalidRange, $"範圍 [{a}..{b}] 的起點大於終點", r.Span);
            return;
        }
        long count = r.IsRange ? b.Value - a.Value + 1 : (r.Space.IsBitSpace() || r.Bit is not null ? 1 : r.EffectiveType.RegisterCount());
        if (!r.IsRange && a.Value + count - 1 > max)
            Error(DiagnosticCodes.InvalidRange, $"{r.EffectiveType.Keyword()} 需要 {count} 個暫存器，超出位址上限", r.Span);

        int limit = (r.Space.IsBitSpace(), isWrite) switch
        {
            (true, false) => MaxReadBits,
            (true, true) => MaxWriteCoils,
            (false, false) => MaxReadRegisters,
            (false, true) => MaxWriteRegisters,
        };
        if (count > limit)
            Error(DiagnosticCodes.InvalidRange,
                $"一次{(isWrite ? "寫入" : "讀取")} {count} 個{(r.Space.IsBitSpace() ? "點" : "暫存器")}，超過協定上限 {limit}", r.Span);

        if (r.IsRange && !r.Space.IsBitSpace() && count % r.EffectiveType.RegisterCount() != 0)
            Error(DiagnosticCodes.RangeNotMultipleOfType,
                $"範圍長度 {count} 不是 {r.EffectiveType.Keyword()}（{r.EffectiveType.RegisterCount()} 個暫存器）的整數倍", r.Span);
    }

    // ───────────── MS2002 ─────────────

    private void CheckLoopBlocking(Block body, Expr? condition, SourceSpan loopSpan, string kind)
    {
        if (condition is not null && ContainsRead(condition)) return;
        if (body.Statements.Any(IsBlocking)) return;
        Error(DiagnosticCodes.LoopWithoutBlocking,
            $"{kind} 迴圈內沒有任何會阻塞的陳述句（delay、wait 或 Modbus 讀寫），會造成忙碌迴圈", loopSpan);
    }

    private bool IsBlocking(Stmt s) => s switch
    {
        DelayStmt or WaitStmt or WriteStmt or ConnectStmt => true,
        UnitStmt u => ContainsRead(u.Value),
        LetStmt l => ContainsRead(l.Value) || (l.Value is CallExpr c && CallBlocks(c)),
        CallStmt c => ContainsRead(c.Call) || CallBlocks(c.Call),
        ReturnStmt r => r.Value is { } rv && ContainsRead(rv),
        ExpectStmt e => ContainsRead(e.Condition),
        LogStmt l => ContainsRead(l.Message),
        FailStmt f => f.Message is { } m && ContainsRead(m),
        IfStmt i => i.Branches.Any(b => ContainsRead(b.Condition) || b.Body.Statements.Any(IsBlocking))
                    || (i.Else?.Statements.Any(IsBlocking) ?? false),
        RepeatStmt r => ContainsRead(r.Count) || r.Body.Statements.Any(IsBlocking),
        WhileStmt w => ContainsRead(w.Condition) || w.Body.Statements.Any(IsBlocking),
        LoopStmt l => l.Body.Statements.Any(IsBlocking),
        TryStmt t => t.Body.Statements.Any(IsBlocking) || t.Catches.Any(c => c.Body.Statements.Any(IsBlocking)),
        _ => false,
    };

    /// <summary>呼叫的副程式（含間接呼叫）本體內有沒有會阻塞的陳述句（D-051）。未定義的副程式視為會阻塞，避免重複報錯。</summary>
    private bool CallBlocks(CallExpr call)
    {
        if (_subs.Find(call.Name) is not { } sub) return true;
        if (_subBlocking.TryGetValue(sub, out var known)) return known;
        _subBlocking[sub] = false;   // 遞迴（MS1124）時不無限展開
        return _subBlocking[sub] = sub.Body.Statements.Any(IsBlocking);
    }

    private static bool ContainsRead(Expr e) => e switch
    {
        RegRef => true,
        CallExpr c => c.Args.Any(ContainsRead),
        ArrayExpr a => a.Items.Any(ContainsRead),
        UnaryExpr u => ContainsRead(u.Operand),
        BinaryExpr b => ContainsRead(b.Left) || ContainsRead(b.Right),
        StringLiteral s => s.Parts.OfType<ExprPart>().Any(p => ContainsRead(p.Expr)),
        _ => false,
    };

    // ───────────── 型別推論 ─────────────

    private StaticType TypeOf(Expr e)
    {
        switch (e)
        {
            case IntLiteral: return StaticType.Int;
            case FloatLiteral: return StaticType.Float;
            case BoolLiteral: return StaticType.Bool;
            case DurationLiteral: return StaticType.Duration;
            case ElapsedExpr: return StaticType.Duration;
            case StringLiteral: return StaticType.String;
            case ArrayExpr: return StaticType.Array;
            case VarExpr v: return Lookup(v.Name)?.Type ?? ConstOf(v.Name)?.Type ?? StaticType.Unknown;
            case RegRef r:
                if (r.Type == DataType.Ascii) return StaticType.String;   // 範圍也是一個字串（D-047）
                if (r.IsRange) return StaticType.Array;
                if (r.Space.IsBitSpace()) return StaticType.Bool;
                if (r.Bit is not null) return StaticType.Int;
                return r.EffectiveType.IsFloat() ? StaticType.Float : StaticType.Int;
            case UnaryExpr u:
                if (u.Op == UnaryOp.Not) return StaticType.Bool;
                var ot = TypeOf(u.Operand);
                return u.Op == UnaryOp.BitNot ? (ot == StaticType.Int ? StaticType.Int : StaticType.Unknown) : ot;
            case BinaryExpr b:
                if (b.Op.IsComparison() || b.Op is BinaryOp.And or BinaryOp.Or) return StaticType.Bool;
                var lt = TypeOf(b.Left);
                var rt = TypeOf(b.Right);
                if (lt == StaticType.Unknown || rt == StaticType.Unknown) return StaticType.Unknown;
                if (b.Op is BinaryOp.Shl or BinaryOp.Shr or BinaryOp.BitAnd or BinaryOp.BitOr)
                    return lt == StaticType.Int && rt == StaticType.Int ? StaticType.Int : StaticType.Unknown;
                if (lt == StaticType.Duration || rt == StaticType.Duration)
                {
                    if (b.Op is BinaryOp.Div && lt == rt) return StaticType.Int;   // dt / 1ms（D-052）
                    if (b.Op is BinaryOp.Add or BinaryOp.Sub && lt == rt) return StaticType.Duration;
                    if (b.Op is BinaryOp.Mul or BinaryOp.Div && rt is StaticType.Int or StaticType.Float) return StaticType.Duration;
                    if (b.Op is BinaryOp.Mul && lt is StaticType.Int or StaticType.Float) return StaticType.Duration;
                    return StaticType.Unknown;
                }
                if (lt == StaticType.Int && rt == StaticType.Int) return StaticType.Int;
                if (lt is StaticType.Int or StaticType.Float && rt is StaticType.Int or StaticType.Float) return StaticType.Float;
                return StaticType.Unknown;
        }
        return StaticType.Unknown;
    }
}

/// <summary>Parse + Analyze 的組合入口。</summary>
public static class ScriptCompiler
{
    public static ParseResult Compile(string source)
    {
        var parsed = ScriptParser.Parse(source);
        if (parsed.Script is null) return parsed;
        var diags = parsed.Diagnostics.Concat(Analyzer.Analyze(parsed.Script))
            .OrderBy(d => d.Span.StartLine).ThenBy(d => d.Span.StartCol).ToList();
        return new ParseResult(parsed.Script, diags);
    }
}
