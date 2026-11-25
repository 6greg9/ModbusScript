using System.Globalization;

namespace ModScript.Runtime;

/// <summary>執行期值（SPEC 6.1）。</summary>
public abstract record Value
{
    public abstract string TypeName { get; }
    public override string ToString() => ValueFormatter.Format(this);
}

public sealed record IntValue(long V) : Value { public override string TypeName => "整數"; public override string ToString() => ValueFormatter.Format(this); }
public sealed record FloatValue(double V) : Value { public override string TypeName => "浮點數"; public override string ToString() => ValueFormatter.Format(this); }
public sealed record BoolValue(bool V) : Value
{
    public static readonly BoolValue True = new(true);
    public static readonly BoolValue False = new(false);
    public static BoolValue Of(bool b) => b ? True : False;
    public override string TypeName => "布林";
    public override string ToString() => ValueFormatter.Format(this);
}
public sealed record DurationValue(TimeSpan V) : Value { public override string TypeName => "時間"; public override string ToString() => ValueFormatter.Format(this); }
public sealed record StringValue(string V) : Value { public override string TypeName => "字串"; public override string ToString() => ValueFormatter.Format(this); }

public sealed record ArrayValue(IReadOnlyList<Value> Items) : Value
{
    public override string TypeName => "陣列";
    public bool Equals(ArrayValue? other) => other is not null && Items.SequenceEqual(other.Items);
    public override int GetHashCode() => Items.Count;
    public override string ToString() => ValueFormatter.Format(this);
}

/// <summary>字串插值與 log 的格式（SPEC 4.6）。</summary>
public static class ValueFormatter
{
    public static string Format(Value v) => v switch
    {
        IntValue i => i.V.ToString(CultureInfo.InvariantCulture),
        FloatValue f => FormatFloat(f.V),
        BoolValue b => b.V ? "ON" : "OFF",
        DurationValue d => FormatDuration(d.V),
        StringValue s => s.V,
        ArrayValue a => "[" + string.Join(", ", a.Items.Select(Format)) + "]",
        _ => v.GetType().Name,
    };

    /// <summary>最短可還原表示（.NET Core 3.0+ 的 "R" 即最短 round-trip）。</summary>
    public static string FormatFloat(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string FormatDuration(TimeSpan t)
    {
        if (t.Ticks % TimeSpan.TicksPerHour == 0 && t != TimeSpan.Zero) return $"{t.Ticks / TimeSpan.TicksPerHour}h";
        if (t.Ticks % TimeSpan.TicksPerMinute == 0 && t != TimeSpan.Zero) return $"{t.Ticks / TimeSpan.TicksPerMinute}m";
        if (t.Ticks % TimeSpan.TicksPerSecond == 0 && t != TimeSpan.Zero) return $"{t.Ticks / TimeSpan.TicksPerSecond}s";
        return t.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "ms";
    }
}
