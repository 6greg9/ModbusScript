namespace ModScript.Language.Ast;

public abstract record Node(SourceSpan Span);

// ───────────────────────── 共用列舉 ─────────────────────────

public enum AddressSpace { Coil, DiscreteInput, InputRegister, HoldingRegister }

/// <summary>暫存器的編碼。Ascii：每個暫存器 2 個 ASCII 字元，範圍讀成一個字串（D-047）。</summary>
public enum DataType { U16, I16, U32, I32, F32, F64, Ascii }

public enum TransportKind { Tcp, Rtu }

public enum UnaryOp { Negate, BitNot, Not }

public enum BinaryOp
{
    Mul, Div, Mod,
    Add, Sub,
    Shl, Shr,
    BitAnd, BitOr,
    Eq, Ne, Lt, Le, Gt, Ge,
    And, Or,
}

/// <summary>catch 可指定的錯誤類別（D-044）。執行期代碼與類別的對應在 Runtime 的 RuntimeCodes.KindOf。</summary>
public enum ErrorKind { Fail, Check, Modbus, Comm, Script, Internal }

public static class AstExtensions
{
    public static string Keyword(this ErrorKind k) => k.ToString().ToLowerInvariant();

    /// <summary>catch 後面的類別名稱 → 類別；未知名稱回傳 null。</summary>
    public static ErrorKind? ParseErrorKind(string name) => name switch
    {
        "fail" => ErrorKind.Fail,
        "check" => ErrorKind.Check,
        "modbus" => ErrorKind.Modbus,
        "comm" => ErrorKind.Comm,
        "script" => ErrorKind.Script,
        "internal" => ErrorKind.Internal,
        _ => null,
    };

    public static int RegisterCount(this DataType t) => t switch
    {
        DataType.U16 or DataType.I16 or DataType.Ascii => 1,
        DataType.U32 or DataType.I32 or DataType.F32 => 2,
        DataType.F64 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    public static bool IsFloat(this DataType t) => t is DataType.F32 or DataType.F64;

    public static bool IsBitSpace(this AddressSpace s) => s is AddressSpace.Coil or AddressSpace.DiscreteInput;

    public static bool IsReadOnly(this AddressSpace s) => s is AddressSpace.DiscreteInput or AddressSpace.InputRegister;

    public static string Keyword(this AddressSpace s) => s switch
    {
        AddressSpace.Coil => "coil",
        AddressSpace.DiscreteInput => "di",
        AddressSpace.InputRegister => "ir",
        AddressSpace.HoldingRegister => "hr",
        _ => "?",
    };

    public static string Keyword(this DataType t) => t.ToString().ToLowerInvariant();

    public static bool IsComparison(this BinaryOp op) => op is >= BinaryOp.Eq and <= BinaryOp.Ge;

    public static string Symbol(this BinaryOp op) => op switch
    {
        BinaryOp.Mul => "*", BinaryOp.Div => "/", BinaryOp.Mod => "%",
        BinaryOp.Add => "+", BinaryOp.Sub => "-",
        BinaryOp.Shl => "<<", BinaryOp.Shr => ">>",
        BinaryOp.BitAnd => "&", BinaryOp.BitOr => "|",
        BinaryOp.Eq => "==", BinaryOp.Ne => "!=", BinaryOp.Lt => "<", BinaryOp.Le => "<=",
        BinaryOp.Gt => ">", BinaryOp.Ge => ">=",
        BinaryOp.And => "and", BinaryOp.Or => "or",
        _ => "?",
    };
}

// ───────────────────────── 腳本與區塊 ─────────────────────────

public sealed record ScriptNode(IReadOnlyList<Stmt> Body, FinallyBlock? Finally, SourceSpan Span) : Node(Span);

public sealed record Block(IReadOnlyList<Stmt> Statements, SourceSpan Span) : Node(Span);

public sealed record FinallyBlock(Block Body, SourceSpan Span) : Node(Span);

// ───────────────────────── 陳述句 ─────────────────────────

public abstract record Stmt(SourceSpan Span) : Node(Span);

/// <summary>connect 的選項值：字面值或名稱（例如 parity N）。</summary>
public sealed record ConnectOption(string Key, Expr? Literal, string? Name, SourceSpan KeySpan, SourceSpan Span) : Node(Span);

/// <summary>connect。Device 為 as 後面的裝置名稱；沒有 as 時為 null（預設裝置，D-049）。</summary>
public sealed record ConnectStmt(TransportKind Transport, StringLiteral Target, IReadOnlyList<ConnectOption> Options, SourceSpan Span,
    string? Device = null, SourceSpan? DeviceSpan = null) : Stmt(Span);

public sealed record UnitStmt(Expr Value, SourceSpan Span) : Stmt(Span);

/// <summary>option key = value。值為名稱時 Name 有值；為字面值時 Literal 有值。</summary>
public sealed record OptionStmt(string Key, SourceSpan KeySpan, string? Name, Expr? Literal, SourceSpan ValueSpan, SourceSpan Span) : Stmt(Span);

public sealed record WriteStmt(RegRef Target, Expr Value, SourceSpan Span) : Stmt(Span);

/// <param name="IsAssignment">true：<c>x = …</c>（D-058），只能指定已宣告的變數；false：<c>let x = …</c>。執行時兩者相同。</param>
public sealed record LetStmt(string Name, SourceSpan NameSpan, Expr Value, SourceSpan Span, bool IsAssignment = false) : Stmt(Span);

/// <summary>
/// 全域常數（D-055）。只能在檔案最上層；值在 script 開始前算好，宣告本身不執行。
/// </summary>
public sealed record ConstDecl(string Name, SourceSpan NameSpan, Expr Value, SourceSpan Span) : Stmt(Span);

/// <param name="HoldFor">`for T`：條件要連續成立這麼久才算過（D-052）。</param>
public sealed record WaitStmt(Expr Condition, Expr? HoldFor, Expr? Every, Expr? Timeout, FailStmt? ElseFail, SourceSpan Span) : Stmt(Span);

public sealed record DelayStmt(Expr Duration, SourceSpan Span) : Stmt(Span);

public sealed record ExpectStmt(Expr Condition, FailStmt? ElseFail, SourceSpan Span) : Stmt(Span);

public sealed record FailStmt(StringLiteral? Message, SourceSpan Span) : Stmt(Span);

public sealed record LogStmt(StringLiteral Message, SourceSpan Span) : Stmt(Span);

public sealed record IfBranch(Expr Condition, Block Body, SourceSpan Span) : Node(Span);

/// <summary>if / else if / else 鏈。Branches[0] 為最前面的 if。</summary>
public sealed record IfStmt(IReadOnlyList<IfBranch> Branches, Block? Else, SourceSpan Span) : Stmt(Span);

public sealed record RepeatStmt(Expr Count, string? IndexName, SourceSpan? IndexSpan, Block Body, SourceSpan Span) : Stmt(Span);

public sealed record WhileStmt(Expr Condition, Expr? Timeout, Block Body, SourceSpan Span) : Stmt(Span);

public sealed record LoopStmt(Block Body, SourceSpan Span) : Stmt(Span);

public sealed record BreakStmt(SourceSpan Span) : Stmt(Span);

/// <summary>結束這一次迭代，進入最內層迴圈的下一次迭代（D-050）。</summary>
public sealed record ContinueStmt(SourceSpan Span) : Stmt(Span);

/// <summary>catch 後面列出的一個類別。名稱未知時 Kind 為 null（Analyzer 回報 MS1115）。</summary>
public sealed record CatchKindRef(string Name, ErrorKind? Kind, SourceSpan Span) : Node(Span);

/// <summary>一個 catch 子句。Kinds 為空表示攔截所有類別。Span 從 catch 關鍵字開始。</summary>
public sealed record CatchClause(IReadOnlyList<CatchKindRef> Kinds, Block Body, SourceSpan Span) : Node(Span)
{
    public bool CatchesAll => Kinds.Count == 0;
}

public sealed record TryStmt(Block Body, IReadOnlyList<CatchClause> Catches, SourceSpan Span) : Stmt(Span);

public sealed record RetryStmt(SourceSpan Span) : Stmt(Span);

/// <summary>副程式的一個參數。</summary>
public sealed record SubParam(string Name, SourceSpan Span) : Node(Span);

/// <summary>
/// 副程式宣告（D-051）。只能在檔案最上層；執行時跳過宣告本身。
/// Span 涵蓋整個本體（和其他複合陳述句相同），NameSpan 為名稱。
/// </summary>
public sealed record SubDecl(string Name, SourceSpan NameSpan, IReadOnlyList<SubParam> Params, Block Body, SourceSpan Span) : Stmt(Span);

/// <summary>單獨一行的呼叫（D-051）。</summary>
public sealed record CallStmt(CallExpr Call, SourceSpan Span) : Stmt(Span);

/// <summary>return / return expr（D-051）。</summary>
public sealed record ReturnStmt(Expr? Value, SourceSpan Span) : Stmt(Span);

// ───────────────────────── 運算式 ─────────────────────────

public abstract record Expr(SourceSpan Span) : Node(Span);

/// <summary>
/// 位址參照。出現在運算式中即為讀取；作為 WriteStmt.Target 時為寫入。
/// Device 為裝置前綴（plc.hr[0]）；沒有前綴時為 null（預設裝置，D-049）。
/// </summary>
public sealed record RegRef(
    AddressSpace Space,
    Expr Index,
    Expr? RangeEnd,
    int? Bit,
    SourceSpan? BitSpan,
    DataType? Type,
    SourceSpan Span,
    string? Device = null,
    SourceSpan? DeviceSpan = null) : Expr(Span)
{
    /// <summary>訊息用的寫法，例如 hr[...]、plc.hr[...]。</summary>
    public string Display => Device is null ? $"{Space.Keyword()}[...]" : $"{Device}.{Space.Keyword()}[...]";

    public DataType EffectiveType => Type ?? DataType.U16;
    public bool IsRange => RangeEnd is not null;
}

public sealed record ArrayExpr(IReadOnlyList<Expr> Items, SourceSpan Span) : Expr(Span);

public sealed record VarExpr(string Name, SourceSpan Span) : Expr(Span);

/// <summary>`elapsed`：從 script 開始經過的時間（Duration，整數毫秒；D-052）。</summary>
public sealed record ElapsedExpr(SourceSpan Span) : Expr(Span);

/// <summary>
/// 呼叫副程式（D-051）。只能是 CallStmt 的內容或 LetStmt 的整個右邊；其他位置由 Analyzer 回報 MS1121。
/// </summary>
public sealed record CallExpr(string Name, SourceSpan NameSpan, IReadOnlyList<Expr> Args, SourceSpan Span) : Expr(Span);

public sealed record UnaryExpr(UnaryOp Op, Expr Operand, SourceSpan Span) : Expr(Span);

public sealed record BinaryExpr(BinaryOp Op, Expr Left, Expr Right, SourceSpan Span) : Expr(Span);

public sealed record IntLiteral(long Value, SourceSpan Span) : Expr(Span);

public sealed record FloatLiteral(double Value, SourceSpan Span) : Expr(Span);

public sealed record BoolLiteral(bool Value, SourceSpan Span) : Expr(Span);

public sealed record DurationLiteral(TimeSpan Value, SourceSpan Span) : Expr(Span);

public abstract record StringPart(SourceSpan Span) : Node(Span);

public sealed record TextPart(string Text, SourceSpan Span) : StringPart(Span);

public sealed record ExprPart(Expr Expr, SourceSpan Span) : StringPart(Span);

/// <summary>字串字面值，已拆解插值。</summary>
public sealed record StringLiteral(IReadOnlyList<StringPart> Parts, SourceSpan Span) : Expr(Span)
{
    /// <summary>沒有插值時的純文字；有插值時為 null。</summary>
    public string? PlainText => Parts.All(p => p is TextPart)
        ? string.Concat(Parts.Cast<TextPart>().Select(p => p.Text))
        : null;
}
