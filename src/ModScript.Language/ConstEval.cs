using ModScript.Language.Ast;

namespace ModScript.Language;

/// <summary>編譯期可判定的型別。</summary>
public enum StaticType { Unknown, Int, Float, Bool, Duration, String, Array }

/// <summary>常數折疊（字面值、全域常數與其運算），供 Analyzer 使用。</summary>
public static class ConstEval
{
    /// <summary>
    /// 回傳 long / double / bool / TimeSpan / string / object[]（陣列），無法在編譯期判定則回傳 null。
    /// <paramref name="constant"/> 查名稱的常數值（D-055）；查不到回傳 null。
    /// </summary>
    public static object? Evaluate(Expr e, Func<string, object?>? constant = null)
    {
        try { return Eval(e, constant); }
        catch (OverflowException) { return null; }
        catch (DivideByZeroException) { return null; }
    }

    public static long? EvaluateInt(Expr e, Func<string, object?>? constant = null) => Evaluate(e, constant) is long l ? l : null;

    public static bool? EvaluateTruthiness(Expr e, Func<string, object?>? constant = null) => Evaluate(e, constant) switch
    {
        bool b => b,
        long l => l != 0,
        _ => null,
    };

    private static object? Eval(Expr e, Func<string, object?>? constant) => e switch
    {
        IntLiteral i => i.Value,
        FloatLiteral f => f.Value,
        BoolLiteral b => b.Value,
        DurationLiteral d => d.Value,
        StringLiteral s => s.PlainText,
        ArrayExpr a => Array(a, constant),
        VarExpr v => constant?.Invoke(v.Name),
        UnaryExpr u => Unary(u.Op, Eval(u.Operand, constant)),
        BinaryExpr b => Binary(b.Op, Eval(b.Left, constant), Eval(b.Right, constant)),
        _ => null,
    };

    private static object[]? Array(ArrayExpr a, Func<string, object?>? constant)
    {
        var items = new object[a.Items.Count];
        for (int i = 0; i < items.Length; i++)
        {
            if (Eval(a.Items[i], constant) is not { } v) return null;
            items[i] = v;
        }
        return items;
    }

    private static object? Unary(UnaryOp op, object? v) => (op, v) switch
    {
        (UnaryOp.Negate, long l) => checked(-l),
        (UnaryOp.Negate, double d) => -d,
        (UnaryOp.Negate, TimeSpan t) => -t,
        (UnaryOp.BitNot, long l) => ~l,
        (UnaryOp.Not, bool b) => !b,
        (UnaryOp.Not, long l) => l == 0,
        _ => null,
    };

    private static object? Binary(BinaryOp op, object? a, object? b)
    {
        if (a is null || b is null) return null;
        if (op is BinaryOp.And or BinaryOp.Or)
        {
            bool? ta = Truth(a), tb = Truth(b);
            if (ta is null || tb is null) return null;
            return op == BinaryOp.And ? ta.Value && tb.Value : ta.Value || tb.Value;
        }
        if (a is long x && b is long y)
        {
            return op switch
            {
                BinaryOp.Add => checked(x + y),
                BinaryOp.Sub => checked(x - y),
                BinaryOp.Mul => checked(x * y),
                BinaryOp.Div => y == 0 ? throw new DivideByZeroException() : checked(x / y),
                BinaryOp.Mod => y == 0 ? throw new DivideByZeroException() : x % y,
                BinaryOp.Shl => y is >= 0 and <= 63 ? x << (int)y : null,
                BinaryOp.Shr => y is >= 0 and <= 63 ? x >> (int)y : null,
                BinaryOp.BitAnd => x & y,
                BinaryOp.BitOr => x | y,
                BinaryOp.Eq => x == y, BinaryOp.Ne => x != y,
                BinaryOp.Lt => x < y, BinaryOp.Le => x <= y,
                BinaryOp.Gt => x > y, BinaryOp.Ge => x >= y,
                _ => null,
            };
        }
        if (a is (long or double) && b is (long or double))
        {
            double p = Convert.ToDouble(a), q = Convert.ToDouble(b);
            return op switch
            {
                BinaryOp.Add => p + q, BinaryOp.Sub => p - q, BinaryOp.Mul => p * q,
                BinaryOp.Div => p / q, BinaryOp.Mod => p % q,
                BinaryOp.Eq => p == q, BinaryOp.Ne => p != q,
                BinaryOp.Lt => p < q, BinaryOp.Le => p <= q,
                BinaryOp.Gt => p > q, BinaryOp.Ge => p >= q,
                _ => null,
            };
        }
        if (a is TimeSpan s && b is TimeSpan t)
        {
            return op switch
            {
                BinaryOp.Add => s + t, BinaryOp.Sub => s - t,
                BinaryOp.Div => s.Ticks / t.Ticks,   // 捨去小數（D-052）
                BinaryOp.Eq => s == t, BinaryOp.Ne => s != t,
                BinaryOp.Lt => s < t, BinaryOp.Le => s <= t,
                BinaryOp.Gt => s > t, BinaryOp.Ge => s >= t,
                _ => null,
            };
        }
        if (a is TimeSpan ts && b is (long or double) && op is BinaryOp.Mul or BinaryOp.Div)
            return op == BinaryOp.Mul ? ts * Convert.ToDouble(b) : ts / Convert.ToDouble(b);
        if (b is TimeSpan ts2 && a is (long or double) && op == BinaryOp.Mul)
            return ts2 * Convert.ToDouble(a);
        if (a is bool m && b is bool n)
            return op switch { BinaryOp.Eq => m == n, BinaryOp.Ne => m != n, _ => null };
        if (a is string p1 && b is string p2)
            return op switch { BinaryOp.Eq => p1 == p2, BinaryOp.Ne => p1 != p2, _ => null };
        return null;
    }

    private static bool? Truth(object v) => v switch { bool b => b, long l => l != 0, _ => null };
}
