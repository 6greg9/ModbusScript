using ModScript.Language;
using ModScript.Language.Ast;

namespace ModScript.Runtime;

/// <summary>運算子的執行期語意（SPEC 6.1）。錯誤以 ScriptFailureException 丟出並指向運算式位置。</summary>
internal static class Operations
{
    private static ScriptFailureException TypeErr(SourceSpan span, string msg) =>
        ScriptFailureException.At(span, RuntimeCodes.TypeError, msg);

    public static bool Truthy(Value v, SourceSpan span) => v switch
    {
        BoolValue b => b.V,
        IntValue i => i.V != 0,
        _ => throw TypeErr(span, $"條件必須是布林或整數，這裡是{v.TypeName} {v}"),
    };

    public static Value Unary(UnaryOp op, Value v, SourceSpan span)
    {
        try
        {
            return (op, v) switch
            {
                (UnaryOp.Negate, IntValue i) => new IntValue(checked(-i.V)),
                (UnaryOp.Negate, FloatValue f) => new FloatValue(-f.V),
                (UnaryOp.Negate, DurationValue d) => new DurationValue(-d.V),
                (UnaryOp.BitNot, IntValue i) => new IntValue(~i.V),
                (UnaryOp.Not, _) => BoolValue.Of(!Truthy(v, span)),
                _ => throw TypeErr(span, $"運算子 {(op == UnaryOp.Negate ? "-" : "~")} 不能用在{v.TypeName}"),
            };
        }
        catch (OverflowException)
        {
            throw ScriptFailureException.At(span, RuntimeCodes.ArithmeticError, "整數溢位");
        }
    }

    public static Value Binary(BinaryOp op, Value a, Value b, SourceSpan span)
    {
        try
        {
            return BinaryCore(op, a, b, span);
        }
        catch (OverflowException)
        {
            throw ScriptFailureException.At(span, RuntimeCodes.ArithmeticError, $"整數溢位（{a} {op.Symbol()} {b}）");
        }
    }

    private static Value BinaryCore(BinaryOp op, Value a, Value b, SourceSpan span)
    {
        if (op.IsComparison()) return BoolValue.Of(Compare(op, a, b, span));

        switch (a, b)
        {
            case (IntValue x, IntValue y):
                return op switch
                {
                    BinaryOp.Add => new IntValue(checked(x.V + y.V)),
                    BinaryOp.Sub => new IntValue(checked(x.V - y.V)),
                    BinaryOp.Mul => new IntValue(checked(x.V * y.V)),
                    BinaryOp.Div => y.V == 0 ? throw DivZero(span) : new IntValue(checked(x.V / y.V)),
                    BinaryOp.Mod => y.V == 0 ? throw DivZero(span) : new IntValue(x.V % y.V),
                    BinaryOp.Shl => new IntValue(x.V << ShiftCount(y.V, span)),
                    BinaryOp.Shr => new IntValue(x.V >> ShiftCount(y.V, span)),
                    BinaryOp.BitAnd => new IntValue(x.V & y.V),
                    BinaryOp.BitOr => new IntValue(x.V | y.V),
                    _ => throw Unsupported(op, a, b, span),
                };
            case (IntValue or FloatValue, IntValue or FloatValue):
            {
                double p = ToDouble(a), q = ToDouble(b);
                return op switch
                {
                    BinaryOp.Add => new FloatValue(p + q),
                    BinaryOp.Sub => new FloatValue(p - q),
                    BinaryOp.Mul => new FloatValue(p * q),
                    BinaryOp.Div => new FloatValue(p / q),
                    BinaryOp.Mod => new FloatValue(p % q),
                    _ => throw Unsupported(op, a, b, span),
                };
            }
            case (DurationValue x, DurationValue y):
                return op switch
                {
                    BinaryOp.Add => new DurationValue(x.V + y.V),
                    BinaryOp.Sub => new DurationValue(x.V - y.V),
                    // 換成數字：dt / 1ms 是毫秒數，捨去小數（D-052）
                    BinaryOp.Div => y.V.Ticks == 0 ? throw DivZero(span) : new IntValue(x.V.Ticks / y.V.Ticks),
                    _ => throw Unsupported(op, a, b, span),
                };
            case (DurationValue d, IntValue or FloatValue) when op is BinaryOp.Mul or BinaryOp.Div:
            {
                var n = ToDouble(b);
                if (op == BinaryOp.Div && n == 0) throw DivZero(span);
                return new DurationValue(op == BinaryOp.Mul ? d.V * n : d.V / n);
            }
            case (IntValue or FloatValue, DurationValue d) when op is BinaryOp.Mul:
                return new DurationValue(d.V * ToDouble(a));
        }
        throw Unsupported(op, a, b, span);
    }

    private static int ShiftCount(long n, SourceSpan span) =>
        n is >= 0 and <= 63 ? (int)n : throw ScriptFailureException.At(span, RuntimeCodes.ValueOutOfRange, $"位移量 {n} 不在 0–63");

    private static ScriptFailureException DivZero(SourceSpan span) =>
        ScriptFailureException.At(span, RuntimeCodes.ArithmeticError, "除以 0");

    private static ScriptFailureException Unsupported(BinaryOp op, Value a, Value b, SourceSpan span) =>
        TypeErr(span, $"運算子 {op.Symbol()} 不能用在{a.TypeName}與{b.TypeName}（{a} {op.Symbol()} {b}）");

    private static double ToDouble(Value v) => v switch
    {
        IntValue i => i.V,
        FloatValue f => f.V,
        _ => throw new InvalidOperationException(),
    };

    private static bool Compare(BinaryOp op, Value a, Value b, SourceSpan span)
    {
        // 相等比較：Bool 與 Int 可互比（ON == 1），陣列逐元素比較
        if (op is BinaryOp.Eq or BinaryOp.Ne)
        {
            bool? eq = Equal(a, b);
            if (eq is null) throw Unsupported(op, a, b, span);
            return op == BinaryOp.Eq ? eq.Value : !eq.Value;
        }
        int c = (a, b) switch
        {
            (IntValue x, IntValue y) => x.V.CompareTo(y.V),
            (IntValue or FloatValue, IntValue or FloatValue) => CompareDouble(ToDouble(a), ToDouble(b)),
            (DurationValue x, DurationValue y) => x.V.CompareTo(y.V),
            _ => throw Unsupported(op, a, b, span),
        };
        if (c == int.MinValue) return false;   // NaN
        return op switch
        {
            BinaryOp.Lt => c < 0,
            BinaryOp.Le => c <= 0,
            BinaryOp.Gt => c > 0,
            _ => c >= 0,
        };
    }

    private static int CompareDouble(double x, double y) =>
        double.IsNaN(x) || double.IsNaN(y) ? int.MinValue : x.CompareTo(y);

    private static bool? Equal(Value a, Value b) => (a, b) switch
    {
        (IntValue x, IntValue y) => x.V == y.V,
        (IntValue or FloatValue, IntValue or FloatValue) => ToDouble(a) == ToDouble(b),
        (BoolValue x, BoolValue y) => x.V == y.V,
        (BoolValue x, IntValue y) => (x.V ? 1 : 0) == y.V,
        (IntValue x, BoolValue y) => x.V == (y.V ? 1 : 0),
        (DurationValue x, DurationValue y) => x.V == y.V,
        (StringValue x, StringValue y) => x.V == y.V,   // D-044：只有 == / != 支援字串
        (ArrayValue x, ArrayValue y) => ArrayEqual(x, y),
        _ => null,
    };

    private static bool? ArrayEqual(ArrayValue x, ArrayValue y)
    {
        if (x.Items.Count != y.Items.Count) return false;
        for (int i = 0; i < x.Items.Count; i++)
        {
            var e = Equal(x.Items[i], y.Items[i]);
            if (e is null) return null;
            if (!e.Value) return false;
        }
        return true;
    }

    /// <summary>寫入 coil 或 bit 時，Bool 或 Int(0/1) 轉為 bool。</summary>
    public static bool ToBit(Value v, SourceSpan span) => v switch
    {
        BoolValue b => b.V,
        IntValue { V: 0 } => false,
        IntValue { V: 1 } => true,
        IntValue i => throw ScriptFailureException.At(span, RuntimeCodes.ValueOutOfRange, $"coil / bit 只能寫入 ON/OFF 或 0/1，這裡是 {i.V}"),
        _ => throw TypeErr(span, $"coil / bit 只能寫入 ON/OFF 或 0/1，這裡是{v.TypeName} {v}"),
    };
}
