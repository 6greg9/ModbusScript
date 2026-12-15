using Antlr4.Runtime;
using ModScript.Language.Ast;
using ModScript.Language.Grammar;

namespace ModScript.Language.Completion;

/// <summary>
/// 補全結果。<see cref="StartOffset"/> 起到游標之間的文字（<see cref="Prefix"/>）會被選中的候選取代。
/// <see cref="Items"/> 是這個位置的所有候選（未依 Prefix 篩選）。
/// </summary>
public sealed record CompletionResult(int StartOffset, string Prefix, IReadOnlyList<CompletionItem> Items, bool TriggerOnEmptyPrefix)
{
    /// <summary>依 Prefix 篩選後的候選：前綴相符在前，其次是包含；比對不分大小寫。</summary>
    public IReadOnlyList<CompletionItem> Matching => ScriptCompletion.Filter(Items, Prefix);

    /// <summary>
    /// 是否該開出清單。自動跳出時：沒有相符、或只剩一個而且已經完全打完就不開；
    /// Prefix 為空時只在 <see cref="TriggerOnEmptyPrefix"/> 的位置開（例如 option 後面）。
    /// 手動（Ctrl+Space）時只要有相符就開。
    /// </summary>
    public bool ShouldOpen(bool explicitRequest)
    {
        var m = Matching;
        if (m.Count == 0) return false;
        if (explicitRequest) return true;
        if (Prefix.Length == 0 && !TriggerOnEmptyPrefix) return false;
        return !(m.Count == 1 && m[0].Text == Prefix);
    }
}

/// <summary>
/// 編輯器自動完成（D-045）。打字到一半時 script 通常是語法錯的，所以不做完整 parse，
/// 而是看游標前面的文字判斷情境：目前這一行自己掃描（處理還沒關的字串與插值），
/// 前面的行用 lexer 切 token，以大括號追蹤區塊（迴圈、catch、finally）與變數範圍。
/// </summary>
public static class ScriptCompletion
{
    private enum BlockKind { Other, If, Loop, Try, Catch, Finally, Sub }

    private sealed class Block(BlockKind kind)
    {
        public BlockKind Kind { get; } = kind;
        public List<string> Variables { get; } = new();
        /// <summary>try 與其 catch 子句共用：這組 try 已經用過的錯誤類別。</summary>
        public HashSet<string> UsedKinds { get; set; } = new();
    }

    private sealed class State
    {
        public List<Block> Stack { get; } = [new Block(BlockKind.Other)];   // [0] 為檔案最外層
        public Block? LastClosed { get; set; }
        public bool HasFinally { get; set; }
        /// <summary>檔案中以 connect … as 宣告的裝置（整個檔案共用，D-049）。</summary>
        public List<string> Devices { get; } = new();
        /// <summary>檔案中的副程式名稱（D-051）。</summary>
        public List<string> Subs { get; } = new();
        /// <summary>有 return 值的副程式（可以寫在 let 的右邊）。</summary>
        public HashSet<string> ValueSubs { get; } = new();
        /// <summary>檔案最上層的 const（整個檔案、含副程式內都看得到，D-055）。</summary>
        public List<string> Consts { get; } = new();

        /// <summary>目前這一層的區塊：在副程式內時從 sub 的區塊算起（迴圈、catch、變數不跨過副程式邊界，D-051）。</summary>
        private IEnumerable<Block> Frame()
        {
            int i = Stack.FindLastIndex(b => b.Kind == BlockKind.Sub);
            return i < 0 ? Stack : Stack.Skip(i);
        }

        public bool InLoop => Frame().Any(b => b.Kind == BlockKind.Loop);
        public bool InCatch => Frame().Any(b => b.Kind == BlockKind.Catch);
        public bool InFinally => Stack.Any(b => b.Kind == BlockKind.Finally);
        public bool InSub => Stack.Any(b => b.Kind == BlockKind.Sub);
        public bool AtTopLevel => Stack.Count == 1;

        public IEnumerable<string> VisibleVariables() =>
            Frame().Reverse().SelectMany(b => b.Variables).Distinct();

        public bool IsDeclared(string name) => Frame().Any(b => b.Variables.Contains(name));
    }

    private static readonly string[] Spaces = ["coil", "di", "hr", "ir"];
    private static readonly string[] Constants = ["ON", "OFF", "true", "false", "elapsed"];   // elapsed（D-052）
    private static readonly string[] Types = ["u16", "i16", "u32", "i32", "f32", "f64", "ascii"];
    private static readonly string[] WaitModifiers = ["for", "every", "timeout", "else"];

    // ───────────────────────── 進入點 ─────────────────────────

    /// <summary>游標在 <paramref name="offset"/> 時的候選；這個位置不該補全（註解、字串文字、數字中間…）時回傳 null。</summary>
    public static CompletionResult? Complete(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var before = text[lineStart..offset];

        var scan = ScanLine(before);
        if (scan.Kind is LineKind.Comment or LineKind.StringText) return null;
        int ctxStart = scan.Kind == LineKind.Interpolation ? scan.InterpolationStart : 0;
        var ctx = before[ctxStart..];

        int p = ctx.Length;
        while (p > 0 && IsIdentChar(ctx[p - 1])) p--;
        var prefix = ctx[p..];
        if (prefix.Length > 0 && char.IsDigit(prefix[0])) return null;   // 數字、時間（500ms）

        var state = Analyze(text, lineStart);
        if (p > 0 && ctx[p - 1] == '.')
        {
            // plc.▌：裝置後面接位址空間（D-049）；其他的 .（bit 索引、範圍）不補全
            int q = p - 1;
            while (q > 0 && IsIdentChar(ctx[q - 1])) q--;
            var name = ctx[q..(p - 1)];
            if (name.Length == 0 || !state.Devices.Contains(name)) return null;
            var head = Lex(ctx[..q]);
            bool statementStart = scan.Kind != LineKind.Interpolation && head.All(t => t.Text == "}");
            var spaces = (statementStart ? new[] { "coil", "hr" } : Spaces)
                .Select(sp => CompletionCatalog.Keyword(sp, CompletionKind.AddressSpace)).ToList();
            return new CompletionResult(lineStart + ctxStart + p, prefix, spaces, true);
        }

        var tokens = Lex(ctx[..p]);
        var (items, trigger) = scan.Kind == LineKind.Interpolation
            ? WithTypes(Expression(tokens, state, []), tokens)
            : LineContext(tokens, state);
        if (items is null || items.Count == 0) return null;
        return new CompletionResult(lineStart + ctxStart + p, prefix, items, trigger);
    }

    /// <summary>依前綴篩選：前綴相符在前，其次是包含；不分大小寫；各組內維持原順序。</summary>
    public static IReadOnlyList<CompletionItem> Filter(IReadOnlyList<CompletionItem> items, string prefix)
    {
        if (prefix.Length == 0) return items;
        var starts = items.Where(i => i.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var contains = items.Where(i => !i.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                        && i.Text.Contains(prefix, StringComparison.OrdinalIgnoreCase));
        return starts.Concat(contains).ToList();
    }

    public static bool IsIdentChar(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    // ───────────────────────── 目前這一行：字串、註解、插值 ─────────────────────────

    private enum LineKind { Code, Comment, StringText, Interpolation }

    private readonly record struct LineScan(LineKind Kind, int InterpolationStart);

    private static LineScan ScanLine(string s)
    {
        bool inString = false;
        int interp = -1;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            char next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (!inString)
            {
                if (c == '"') { inString = true; interp = -1; }
                else if (c == '#' || (c == '/' && next == '/')) return new LineScan(LineKind.Comment, 0);
                continue;
            }
            if (interp >= 0)
            {
                if (c == '}') interp = -1;
                else if (c == '"') { inString = false; interp = -1; }
                continue;
            }
            switch (c)
            {
                case '\\': i++; break;
                case '"': inString = false; break;
                case '{' when next == '{': i++; break;
                case '{': interp = i + 1; break;
                case '}' when next == '}': i++; break;
            }
        }
        if (!inString) return new LineScan(LineKind.Code, 0);
        return interp >= 0 ? new LineScan(LineKind.Interpolation, interp) : new LineScan(LineKind.StringText, 0);
    }

    // ───────────────────────── 前面的行：區塊與變數 ─────────────────────────

    private static List<IToken> Lex(string text)
    {
        var lexer = new ModScriptLexer(new AntlrInputStream(text));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens().Where(t => t.Channel == TokenConstants.DefaultChannel && t.Type != ModScriptLexer.NL).ToList();
    }

    private static bool IsKeyword(IToken t, string word) => t.Type != ModScriptLexer.ID && t.Type != ModScriptLexer.STRING && t.Text == word;

    private static State Analyze(string text, int lineStart)
    {
        var state = new State();
        var lexer = new ModScriptLexer(new AntlrInputStream(text));
        lexer.RemoveErrorListeners();
        var all = lexer.GetAllTokens().Where(t => t.Channel == TokenConstants.DefaultChannel).ToList();
        state.HasFinally = all.Any(t => IsKeyword(t, "finally"));
        CollectDevices(all, text.AsSpan(0, lineStart).Count('\n') + 1, state);

        var line = new List<IToken>();
        foreach (var t in all)
        {
            if (t.StartIndex >= lineStart) break;
            if (t.Type == ModScriptLexer.NL)
            {
                ApplyLine(line, state);
                line.Clear();
            }
            else line.Add(t);
        }
        ApplyLine(line, state);
        return state;
    }

    /// <summary>套用一整行（前面已完成的行）對區塊與變數的影響。</summary>
    private static void ApplyLine(List<IToken> line, State state)
    {
        if (line.Count == 0) return;
        int k = 0;
        while (k < line.Count && line[k].Text == "}") { Pop(state); k++; }
        if (k == line.Count) return;

        var first = line[k];
        string? pendingVar = null;
        for (int i = k; i < line.Count; i++)
        {
            var t = line[i];
            if (IsKeyword(t, "let") && i + 1 < line.Count && line[i + 1].Type == ModScriptLexer.ID)
                Declare(state, line[i + 1].Text);
            else if (IsKeyword(t, "as") && i + 1 < line.Count && line[i + 1].Type == ModScriptLexer.ID)
                pendingVar = line[i + 1].Text;
            else if (t.Text == "{" && t.Type != ModScriptLexer.STRING)
            {
                var block = new Block(KindOf(first));
                if (block.Kind == BlockKind.Catch)
                {
                    if (state.LastClosed is { Kind: BlockKind.Try or BlockKind.Catch } prev && k > 0) block.UsedKinds = prev.UsedKinds;
                    foreach (var kind in line.Skip(k + 1).TakeWhile(x => x.Text != "{").Where(x => x.Text != ","))
                        block.UsedKinds.Add(kind.Text);
                }
                if (block.Kind == BlockKind.Try) block.UsedKinds = new HashSet<string>();
                if (block.Kind == BlockKind.Sub)   // 參數是副程式最外層的變數
                    block.Variables.AddRange(line.Skip(k + 1).TakeWhile(x => x.Text != "{").Where(x => x.Type == ModScriptLexer.ID).Skip(1).Select(x => x.Text));
                if (pendingVar is not null) block.Variables.Add(pendingVar);
                state.Stack.Add(block);
                pendingVar = null;
            }
            else if (t.Text == "}") Pop(state);
        }
    }

    /// <summary>connect … as 名稱、sub 名稱、const 名稱（游標所在的第 <paramref name="cursorLine"/> 行除外）。</summary>
    private static void CollectDevices(List<IToken> all, int cursorLine, State state)
    {
        var line = new List<IToken>();
        void Flush()
        {
            if (line.Count > 0 && IsKeyword(line[0], "connect") && line[0].Line != cursorLine)
            {
                int i = line.FindIndex(t => IsKeyword(t, "as"));
                if (i >= 0 && i + 1 < line.Count && line[i + 1].Type == ModScriptLexer.ID && !state.Devices.Contains(line[i + 1].Text))
                    state.Devices.Add(line[i + 1].Text);
            }
            if (line.Count > 1 && IsKeyword(line[0], "sub") && line[0].Line != cursorLine && line[1].Type == ModScriptLexer.ID
                && !state.Subs.Contains(line[1].Text))
                state.Subs.Add(line[1].Text);
            if (line.Count > 1 && IsKeyword(line[0], "const") && line[0].Line != cursorLine && line[1].Type == ModScriptLexer.ID
                && !state.Consts.Contains(line[1].Text))
                state.Consts.Add(line[1].Text);
            line.Clear();
        }
        foreach (var t in all)
        {
            if (t.Type == ModScriptLexer.NL) Flush();
            else line.Add(t);
        }
        Flush();
        CollectValueSubs(all, cursorLine, state);
    }

    /// <summary>有 return 值的 sub（`let x = ▌` 只列這些，D-051）：sub 本體內有「return 後面還有東西」的那一行。</summary>
    private static void CollectValueSubs(List<IToken> all, int cursorLine, State state)
    {
        string? pending = null, current = null;
        int depth = 0, subDepth = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var t = all[i];
            if (t.Type == ModScriptLexer.STRING) continue;
            if (IsKeyword(t, "sub") && depth == 0 && i + 1 < all.Count && all[i + 1].Type == ModScriptLexer.ID)
                pending = all[i + 1].Text;
            else if (t.Text == "{")
            {
                if (pending is not null && current is null) (current, subDepth, pending) = (pending, depth, null);
                depth++;
            }
            else if (t.Text == "}")
            {
                depth = Math.Max(0, depth - 1);
                if (current is not null && depth == subDepth) current = null;
            }
            else if (IsKeyword(t, "return") && current is not null && t.Line != cursorLine
                     && i + 1 < all.Count && all[i + 1].Type != ModScriptLexer.NL && all[i + 1].Text != "}")
                state.ValueSubs.Add(current);
        }
    }

    private static BlockKind KindOf(IToken first) => first.Text switch
    {
        "if" or "else" => BlockKind.If,
        "repeat" or "while" or "loop" => BlockKind.Loop,
        "try" => BlockKind.Try,
        "catch" => BlockKind.Catch,
        "finally" => BlockKind.Finally,
        "sub" => BlockKind.Sub,
        _ => BlockKind.Other,
    };

    private static void Pop(State state)
    {
        if (state.Stack.Count <= 1) return;
        state.LastClosed = state.Stack[^1];
        state.Stack.RemoveAt(state.Stack.Count - 1);
    }

    private static void Declare(State state, string name)
    {
        if (!state.IsDeclared(name)) state.Stack[^1].Variables.Add(name);
    }

    // ───────────────────────── 目前這一行：情境 ─────────────────────────

    private static (IReadOnlyList<CompletionItem>? Items, bool Trigger) LineContext(List<IToken> tokens, State state)
    {
        // 行首的 } 先關掉區塊（例如 } else {、} catch comm {）
        int k = 0;
        while (k < tokens.Count && tokens[k].Text == "}") { Pop(state); k++; }
        var rest = tokens.Skip(k).ToList();

        if (rest.Count == 0)
        {
            if (k == 0) return (StatementStart(state), false);
            var after = new List<CompletionItem>();
            if (state.LastClosed?.Kind == BlockKind.If) after.Add(CompletionCatalog.Keyword("else"));
            if (state.LastClosed?.Kind is BlockKind.Try or BlockKind.Catch) after.Add(CompletionCatalog.Keyword("catch"));
            return (after, false);
        }

        var first = rest[0];
        var last = rest[^1];
        switch (first.Text)
        {
            case "else" when k > 0:
                if (rest.Count == 1) return ([CompletionCatalog.Keyword("if")], false);
                return IsKeyword(rest[1], "if") ? (Expression(rest.Skip(2).ToList(), state, []), false) : (null, false);

            case "catch" when k > 0:
                if (!IsKeyword(last, "catch") && last.Text != ",") return (null, false);
                var used = new HashSet<string>(rest.Skip(1).Where(t => t.Text != ",").Select(t => t.Text));
                if (state.LastClosed is { Kind: BlockKind.Try or BlockKind.Catch } group) used.UnionWith(group.UsedKinds);
                return (Enum.GetValues<ErrorKind>()
                    .Where(e => !used.Contains(e.Keyword()))
                    .Select(e => new CompletionItem(e.Keyword(), CompletionKind.ErrorKind, CompletionCatalog.ErrorKinds[e]))
                    .ToList(), true);

            case "connect":
                return (Connect(rest), true);

            case "option":
                if (rest.Count == 1)
                    return (CompletionCatalog.OptionKeys.Select(o => new CompletionItem(o.Key, CompletionKind.Option, o.Value)).ToList(), true);
                if (rest.Count == 3 && rest[2].Text == "=" && CompletionCatalog.OptionValues.TryGetValue(rest[1].Text, out var values))
                    return (values.Select(v => new CompletionItem(v.Value, CompletionKind.Option, v.Description)).ToList(), true);
                return (null, false);

            case "let":
            case var _ when first.Type == ModScriptLexer.ID && rest.Count >= 2 && rest[1].Text == "=":   // x = …（D-058）
                int eq = rest.FindIndex(t => t.Text == "=");
                if (eq < 0) return (null, false);
                if (eq == rest.Count - 1 && Expression([], state, []) is { } exprItems)   // let x = ▌：也可以是呼叫（D-051）
                    return (exprItems.Concat(SubItems(state, valueOnly: true)).ToList(), false);
                return WithTypes(Expression(rest.Skip(eq + 1).ToList(), state, []), rest);

            case "const":
                // const X = ▌：值只能是常數運算式（D-055），只列常數與 ON / OFF / true / false
                int ceq = rest.FindIndex(t => t.Text == "=");
                if (ceq < 0) return (null, false);
                return (Expression(rest.Skip(ceq + 1).ToList(), state, [], constOnly: true), false);

            case "unit" or "delay" or "if" or "return":
                return WithTypes(Expression(rest.Skip(1).ToList(), state, []), rest);

            case "wait":
                return WithTypes(Clauses(rest, state, WaitModifiers), rest);
            case "expect":
                return WithTypes(Clauses(rest, state, ["else"]), rest);
            case "while":
                return WithTypes(Clauses(rest, state, ["timeout"]), rest);
            case "repeat":
                if (rest.Any(t => IsKeyword(t, "as"))) return (null, false);
                return WithTypes(Expression(rest.Skip(1).ToList(), state, ["as"], logic: false), rest);   // 次數是整數

            case "coil" or "di" or "hr" or "ir":
            case var _ when first.Type == ModScriptLexer.ID && rest.Count >= 3 && rest[1].Text == "." && state.Devices.Contains(first.Text):
                int assign = rest.FindIndex(t => t.Text == "=");
                var exprTokens = assign < 0 ? rest : rest.Skip(assign + 1).ToList();
                if (assign < 0 && EndsOperand(last)) return (null, false);   // hr[0]▌ 後面只能接 = 或 :
                return WithTypes(Expression(exprTokens, state, []), rest);

            case var _ when first.Type == ModScriptLexer.ID && rest.Count >= 2 && rest[1].Text == "(":
                // 呼叫的引數（D-051）
                return WithTypes(Expression(rest.Skip(1).ToList(), state, []), rest);
        }
        return (null, false);
    }

    /// <param name="valueOnly">只列有 return 值的副程式（let 的右邊）。</param>
    private static IEnumerable<CompletionItem> SubItems(State state, bool valueOnly = false) =>
        state.Subs.Where(s => !valueOnly || state.ValueSubs.Contains(s))
            .Select(s => new CompletionItem(s, CompletionKind.Subroutine, CompletionCatalog.SubDescription));

    /// <summary>位址後的 :（hr[0]:▌）一律給型別，並自動跳出。</summary>
    private static (IReadOnlyList<CompletionItem>? Items, bool Trigger) WithTypes(IReadOnlyList<CompletionItem>? items, List<IToken> tokens)
    {
        if (TypeContext(tokens) is { } types) return (types, true);
        return (items, false);
    }

    private static IReadOnlyList<CompletionItem>? TypeContext(List<IToken> tokens)
    {
        if (tokens.Count < 2 || tokens[^1].Text != ":" || tokens[^2].Text != "]") return null;
        int depth = 0;
        for (int i = tokens.Count - 2; i >= 0; i--)
        {
            if (tokens[i].Text == "]") depth++;
            else if (tokens[i].Text == "[" && --depth == 0)
            {
                if (i == 0 || tokens[i - 1].Text is not ("hr" or "ir")) return [];
                return Types.Select(t => CompletionCatalog.Keyword(t, CompletionKind.Type)).ToList();
            }
        }
        return null;
    }

    private static IReadOnlyList<CompletionItem>? Connect(List<IToken> rest)
    {
        if (rest.Count == 1) return [CompletionCatalog.Keyword("tcp"), CompletionCatalog.Keyword("rtu")];
        if (rest.Count < 3 || rest[2].Type != ModScriptLexer.STRING) return null;
        var opts = rest.Skip(3).ToList();
        if (opts.Any(t => IsKeyword(t, "as"))) return null;   // as 之後是裝置名稱
        if (opts.Count % 2 == 1)
            return opts[^1].Text == "parity"
                ? CompletionCatalog.ParityValues.Select(v => new CompletionItem(v.Value, CompletionKind.Option, v.Description)).ToList()
                : null;
        var allowed = rest[1].Text == "rtu" ? new[] { "baud", "parity", "stopbits", "unit", "timeout" } : ["unit", "timeout"];
        var used = opts.Where((_, i) => i % 2 == 0).Select(t => t.Text).ToHashSet();
        return allowed.Where(o => !used.Contains(o))
            .Select(o => new CompletionItem(o, CompletionKind.Option, CompletionCatalog.ConnectOptions[o]))
            .Append(new CompletionItem("as", CompletionKind.Keyword, CompletionCatalog.ConnectAs))
            .ToList();
    }

    /// <summary>
    /// wait / expect / while：條件之後依序可接的關鍵字（wait 是 every → timeout → else）。
    /// 已寫過的、以及順序在它之前的都不再列出；else 後面只能接 fail。
    /// </summary>
    private static IReadOnlyList<CompletionItem>? Clauses(List<IToken> rest, State state, string[] modifiers)
    {
        if (IsKeyword(rest[^1], "else")) return [CompletionCatalog.Keyword("fail")];
        int lastIdx = -1, lastMod = -1;
        for (int i = 1; i < rest.Count; i++)
        {
            int m = Array.IndexOf(modifiers, rest[i].Text);
            if (m >= 0 && rest[i].Type != ModScriptLexer.ID) { lastIdx = i; lastMod = m; }
        }
        if (lastMod >= 0 && modifiers[lastMod] == "else") return null;   // else fail "…" 之後
        var remaining = modifiers.Skip(lastMod + 1).ToArray();
        // for / every / timeout 後面是時間，不接 and / or
        return Expression(rest.Skip(lastIdx < 0 ? 1 : lastIdx + 1).ToList(), state, remaining, logic: lastMod < 0);
    }

    // ───────────────────────── 運算式 ─────────────────────────

    /// <summary>
    /// 運算式位置的候選。最後一個 token 是運算元（值、變數、位址…）時，後面只能接運算子：
    /// 列出 <paramref name="modifiers"/>（例如 wait 的 every）與 and / or；否則列出值。
    /// </summary>
    /// <param name="constOnly">const 的值：只列常數與字面值常數（不列變數、位址、elapsed）。</param>
    private static IReadOnlyList<CompletionItem>? Expression(List<IToken> tokens, State state, string[] modifiers, bool logic = true, bool constOnly = false)
    {
        if (tokens.Count > 0 && EndsOperand(tokens[^1]))
        {
            var after = modifiers.Select(m => CompletionCatalog.Keyword(m)).ToList();
            if (logic && !InsideBrackets(tokens))
                after.AddRange([CompletionCatalog.Keyword("and"), CompletionCatalog.Keyword("or")]);
            return after;
        }
        if (tokens.Count > 0 && !StartsOperand(tokens[^1])) return null;

        var items = new List<CompletionItem>();
        if (constOnly)
        {
            items.AddRange(state.Consts.Select(c => new CompletionItem(c, CompletionKind.Constant, CompletionCatalog.ConstDescription)));
            items.AddRange(Constants.Where(c => c != "elapsed").Select(c => CompletionCatalog.Keyword(c, CompletionKind.Constant)));
            items.Add(CompletionCatalog.Keyword("not"));
            return items;
        }
        items.AddRange(state.VisibleVariables().Select(v => new CompletionItem(v, CompletionKind.Variable, "變數")));
        items.AddRange(state.Consts.Where(c => !state.IsDeclared(c))
            .Select(c => new CompletionItem(c, CompletionKind.Constant, CompletionCatalog.ConstDescription)));
        items.AddRange(state.Devices.Select(d => new CompletionItem(d, CompletionKind.Device, CompletionCatalog.DeviceDescription)));
        if (state.InCatch)
            items.AddRange(CompletionCatalog.ErrorVariables.Select(v => new CompletionItem(v.Key, CompletionKind.Variable, v.Value)));
        items.AddRange(Spaces.Select(s => CompletionCatalog.Keyword(s, CompletionKind.AddressSpace)));
        items.AddRange(Constants.Select(c => CompletionCatalog.Keyword(c, CompletionKind.Constant)));
        items.Add(CompletionCatalog.Keyword("not"));
        return items;
    }

    private static readonly HashSet<string> OperandEndKeywords = ["ON", "OFF", "true", "false", "elapsed", "u16", "i16", "u32", "i32", "f32", "f64", "ascii"];

    private static bool EndsOperand(IToken t) =>
        t.Type is ModScriptLexer.ID or ModScriptLexer.INT or ModScriptLexer.HEX or ModScriptLexer.FLOAT
            or ModScriptLexer.DURATION or ModScriptLexer.STRING
        || t.Text is ")" or "]"
        || OperandEndKeywords.Contains(t.Text);

    /// <summary>後面要接一個值的 token：運算子、括號、逗號與引導運算式的關鍵字。</summary>
    private static bool StartsOperand(IToken t) => t.Text is
        "(" or "[" or "," or "=" or ".." or "+" or "-" or "*" or "/" or "%" or "<<" or ">>" or "&" or "|" or "~"
        or "==" or "!=" or "<" or "<=" or ">" or ">="
        or "not" or "and" or "or" or "for" or "every" or "timeout";

    private static bool InsideBrackets(List<IToken> tokens)
    {
        int depth = 0;
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            switch (tokens[i].Text)
            {
                case "]" or ")": depth++; break;
                case "(" when depth == 0: return false;
                case "[" when depth == 0: return true;
                case "(" or "[": depth--; break;
            }
        }
        return false;
    }

    // ───────────────────────── 行首 ─────────────────────────

    private static IReadOnlyList<CompletionItem> StatementStart(State state)
    {
        var words = new List<string>();
        if (!state.InSub) words.AddRange(["connect", "unit", "option"]);   // 副程式內不可使用（MS1125）
        words.AddRange(["let", "wait", "delay", "expect", "fail", "log", "if", "repeat"]);
        if (!state.InFinally) words.AddRange(["while", "loop"]);       // MS1111
        if (state.InLoop) words.AddRange(["break", "continue"]);
        words.Add("try");
        if (state.InCatch && !state.InFinally) words.Add("retry");
        if (state.InSub) words.Add("return");
        if (state.AtTopLevel) words.AddRange(["const", "sub"]);   // 只能在最上層（MS1127、MS1125）
        if (state.AtTopLevel && !state.HasFinally) words.Add("finally");
        var items = words.Select(w => CompletionCatalog.Keyword(w)).ToList();
        items.AddRange(new[] { "coil", "hr" }.Select(s => CompletionCatalog.Keyword(s, CompletionKind.AddressSpace)));   // 可寫入的空間
        items.AddRange(state.Devices.Select(d => new CompletionItem(d, CompletionKind.Device, CompletionCatalog.DeviceDescription)));
        items.AddRange(state.VisibleVariables().Select(v => new CompletionItem(v, CompletionKind.Variable, "變數")));   // x = …（D-058）
        items.AddRange(SubItems(state));
        return items;
    }
}
