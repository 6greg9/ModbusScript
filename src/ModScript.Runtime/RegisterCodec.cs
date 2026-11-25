using System.Buffers.Binary;
using System.Globalization;
using ModScript.Language.Ast;

namespace ModScript.Runtime;

/// <summary>
/// 32/64 位元型別的 byte/word 順序。以 32 位元值 0xAABBCCDD 的位元組 A B C D 表示：
/// ABCD = big-endian；CDAB = word 交換；BADC = word 內 byte 交換；DCBA = 完全反轉。
/// 64 位元延伸：CDAB 為 word 順序整個反轉，BADC 為每個 word 內 byte 交換，DCBA 兩者皆做。
/// </summary>
public enum ByteOrder { ABCD, CDAB, BADC, DCBA }

/// <summary>暫存器 ⇄ 數值的轉換（SPEC 8.4）。u16/i16 不受 byteorder 影響。</summary>
public static class RegisterCodec
{
    private static bool WordSwap(ByteOrder o) => o is ByteOrder.CDAB or ByteOrder.DCBA;
    private static bool ByteSwap(ByteOrder o) => o is ByteOrder.BADC or ByteOrder.DCBA;

    /// <summary>big-endian 位元組 → 依 byteorder 排列的暫存器。</summary>
    public static ushort[] ToRegisters(ReadOnlySpan<byte> bigEndian, ByteOrder order)
    {
        int n = bigEndian.Length / 2;
        var words = new ushort[n];
        for (int i = 0; i < n; i++)
        {
            ushort w = (ushort)((bigEndian[2 * i] << 8) | bigEndian[2 * i + 1]);
            if (ByteSwap(order)) w = BinaryPrimitives.ReverseEndianness(w);
            words[i] = w;
        }
        if (WordSwap(order)) Array.Reverse(words);
        return words;
    }

    /// <summary>依 byteorder 排列的暫存器 → big-endian 位元組。</summary>
    public static byte[] FromRegisters(ReadOnlySpan<ushort> registers, ByteOrder order)
    {
        var words = registers.ToArray();
        if (WordSwap(order)) Array.Reverse(words);
        var bytes = new byte[words.Length * 2];
        for (int i = 0; i < words.Length; i++)
        {
            ushort w = ByteSwap(order) ? BinaryPrimitives.ReverseEndianness(words[i]) : words[i];
            bytes[2 * i] = (byte)(w >> 8);
            bytes[2 * i + 1] = (byte)w;
        }
        return bytes;
    }

    // ───────────── encode ─────────────

    /// <summary>整數編碼；超出型別範圍丟 <see cref="ArgumentOutOfRangeException"/>（不截斷）。</summary>
    public static ushort[] EncodeInt(long value, DataType type, ByteOrder order)
    {
        void Check(long min, long max)
        {
            if (value < min || value > max)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"{value} 超出 {type.Keyword()} 範圍 {min}–{max}");
        }
        switch (type)
        {
            case DataType.U16: Check(0, ushort.MaxValue); return [(ushort)value];
            case DataType.I16: Check(short.MinValue, short.MaxValue); return [(ushort)(short)value];
            case DataType.U32:
            {
                Check(0, uint.MaxValue);
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)value);
                return ToRegisters(b, order);
            }
            case DataType.I32:
            {
                Check(int.MinValue, int.MaxValue);
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteInt32BigEndian(b, (int)value);
                return ToRegisters(b, order);
            }
            case DataType.F32:
            case DataType.F64:
                return EncodeFloat(value, type, order);
        }
        throw new ArgumentOutOfRangeException(nameof(type));
    }

    public static ushort[] EncodeFloat(double value, DataType type, ByteOrder order)
    {
        switch (type)
        {
            case DataType.F32:
            {
                if (double.IsFinite(value) && Math.Abs(value) > float.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(value), value, $"{ValueFormatter.FormatFloat(value)} 超出 f32 範圍");
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteSingleBigEndian(b, (float)value);
                return ToRegisters(b, order);
            }
            case DataType.F64:
            {
                Span<byte> b = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleBigEndian(b, value);
                return ToRegisters(b, order);
            }
        }
        throw new ArgumentException($"{type.Keyword()} 需要整數值，不能寫入浮點數 {ValueFormatter.FormatFloat(value)}");
    }

    // ───────────── decode ─────────────

    public static long DecodeInt(ReadOnlySpan<ushort> regs, DataType type, ByteOrder order) => type switch
    {
        DataType.U16 => regs[0],
        DataType.I16 => (short)regs[0],
        DataType.U32 => BinaryPrimitives.ReadUInt32BigEndian(FromRegisters(regs[..2], order)),
        DataType.I32 => BinaryPrimitives.ReadInt32BigEndian(FromRegisters(regs[..2], order)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// 浮點解碼。f32 會轉成「該 float 最短十進位表示」對應的 double，
    /// 讓 3.14f 讀回來是 3.14 而不是 3.140000104904175（見 docs/decisions.md D-012）。
    /// </summary>
    public static double DecodeFloat(ReadOnlySpan<ushort> regs, DataType type, ByteOrder order)
    {
        switch (type)
        {
            case DataType.F32:
                var f = BinaryPrimitives.ReadSingleBigEndian(FromRegisters(regs[..2], order));
                if (!float.IsFinite(f)) return f;
                return double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            case DataType.F64:
                return BinaryPrimitives.ReadDoubleBigEndian(FromRegisters(regs[..4], order));
        }
        throw new ArgumentOutOfRangeException(nameof(type));
    }

    /// <summary>以 <see cref="Value"/> 進行編碼（Int / Float）。</summary>
    public static ushort[] Encode(Value v, DataType type, ByteOrder order) => v switch
    {
        IntValue i => EncodeInt(i.V, type, order),
        FloatValue f when type.IsFloat() => EncodeFloat(f.V, type, order),
        FloatValue f => throw new ArgumentException($"{type.Keyword()} 需要整數值，不能寫入浮點數 {ValueFormatter.FormatFloat(f.V)}"),
        _ => throw new ArgumentException($"{type.Keyword()} 需要數值，不能寫入{v.TypeName} {v}"),
    };

    public static Value Decode(ReadOnlySpan<ushort> regs, DataType type, ByteOrder order) =>
        type.IsFloat() ? new FloatValue(DecodeFloat(regs, type, order)) : new IntValue(DecodeInt(regs, type, order));

    // ───────────── ASCII（D-047） ─────────────

    /// <summary>暫存器 → 位元組：預設高位元組是第一個字元（AB），<paramref name="lowFirst"/> 時低位元組在前（BA）。</summary>
    private static byte[] AsciiBytes(ReadOnlySpan<ushort> regs, bool lowFirst)
    {
        var bytes = new byte[regs.Length * 2];
        for (int i = 0; i < regs.Length; i++)
        {
            byte hi = (byte)(regs[i] >> 8), lo = (byte)regs[i];
            bytes[2 * i] = lowFirst ? lo : hi;
            bytes[2 * i + 1] = lowFirst ? hi : lo;
        }
        return bytes;
    }

    /// <summary>
    /// 暫存器 → 字串：遇到第一個 0x00 結束，去掉尾端空白；不可列印的位元組（0x01–0x1F、0x7F–0xFF）寫成 \xNN。
    /// </summary>
    public static string DecodeAscii(ReadOnlySpan<ushort> regs, bool lowFirst)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var b in AsciiBytes(regs, lowFirst))
        {
            if (b == 0) break;
            if (b is >= 0x20 and <= 0x7E) sb.Append((char)b);
            else sb.Append("\\x").Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString().TrimEnd(' ');
    }

    /// <summary>
    /// 字串 → <paramref name="registerCount"/> 個暫存器：只接受可列印 ASCII（0x20–0x7E），
    /// 比範圍長或有其他字元時丟 <see cref="ArgumentOutOfRangeException"/>（不截斷）；不足的部分補 0x00。
    /// </summary>
    public static ushort[] EncodeAscii(string text, int registerCount, bool lowFirst)
    {
        int capacity = registerCount * 2;
        foreach (var c in text)
        {
            if (c is < (char)0x20 or > (char)0x7E)
                throw new ArgumentOutOfRangeException(nameof(text), text,
                    $"ascii 只能寫入可列印的 ASCII 字元，\"{text}\" 含有 {(c < 0x80 ? $"控制字元 0x{(int)c:X2}" : $"'{c}'")}");
        }
        if (text.Length > capacity)
            throw new ArgumentOutOfRangeException(nameof(text), text,
                $"字串有 {text.Length} 個字元，超過範圍可放的 {capacity} 個（{registerCount} 個暫存器）");
        var regs = new ushort[registerCount];
        for (int i = 0; i < registerCount; i++)
        {
            byte first = 2 * i < text.Length ? (byte)text[2 * i] : (byte)0;
            byte second = 2 * i + 1 < text.Length ? (byte)text[2 * i + 1] : (byte)0;
            regs[i] = lowFirst ? (ushort)((second << 8) | first) : (ushort)((first << 8) | second);
        }
        return regs;
    }
}
