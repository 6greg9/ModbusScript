using ModScript.Runtime;
using ModScript.Runtime.Transport;
using static ModScript.Runtime.Tests.TestHelpers;
using FC = ModScript.Runtime.Transport.ModbusFunctionCodes;

namespace ModScript.Runtime.Tests;

/// <summary>:ascii 型別（D-047）。</summary>
public class AsciiTests
{
    private static FakeTransport WithRegisters(ushort start, params ushort[] values)
    {
        var fake = new FakeTransport();
        values.CopyTo(fake.HoldingRegisters, start);
        return fake;
    }

    // ───────────── codec ─────────────

    [Theory]
    [InlineData(new ushort[] { 0x4142, 0x4331, 0x3200 }, false, "ABC12")]          // 遇到 0x00 結束
    [InlineData(new ushort[] { 0x4142, 0x2020, 0x2020 }, false, "AB")]             // 去掉尾端空白
    [InlineData(new ushort[] { 0x2041, 0x2042, 0x0043 }, false, " A B")]           // 前面、中間的空白保留；0x00 之後忽略
    [InlineData(new ushort[] { 0x4241, 0x3143, 0x0032 }, true, "ABC12")]           // BA：低位元組在前
    [InlineData(new ushort[] { 0xA4A4, 0x0141 }, false, "\\xA4\\xA4\\x01A")]        // 不可列印 → \xNN
    [InlineData(new ushort[] { 0x0000 }, false, "")]
    public void DecodeAscii(ushort[] regs, bool lowFirst, string expected) =>
        Assert.Equal(expected, RegisterCodec.DecodeAscii(regs, lowFirst));

    [Fact]
    public void EncodeAscii_PadsAndOrders()
    {
        Assert.Equal(new ushort[] { 0x4F4B, 0x0000, 0x0000 }, RegisterCodec.EncodeAscii("OK", 3, false));
        Assert.Equal(new ushort[] { 0x4142, 0x4300 }, RegisterCodec.EncodeAscii("ABC", 2, false));   // 奇數長度補 0x00
        Assert.Equal(new ushort[] { 0x4241, 0x0043 }, RegisterCodec.EncodeAscii("ABC", 2, true));
        Assert.Equal(new ushort[] { 0x0000 }, RegisterCodec.EncodeAscii("", 1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.EncodeAscii("ABCDE", 2, false));   // 太長不截斷
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.EncodeAscii("溫度", 2, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.EncodeAscii("a\nb", 2, false));
    }

    // ───────────── 執行 ─────────────

    [Fact]
    public async Task Read_CompareAndInterpolate()
    {
        var o = await Run(Connect + """
            let model = hr[100..104]:ascii
            log "型號 [{model}]"
            expect model == "ABC12"
            expect hr[100..104]:ascii != "abc12"
            log "{ir[0]:ascii}|{hr[100]:ascii}"
            """, WithRegisters(100, 0x4142, 0x4331, 0x3220, 0x2000, 0xFFFF));
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { "型號 [ABC12]", "|AB" }, o.Logs);
        // 一次讀 5 個暫存器（FC03）
        Assert.Contains(o.Fake.Calls, c => c.FunctionCode == FC.ReadHoldingRegisters && c.Start == 100 && c.Count == 5);
    }

    [Fact]
    public async Task AsciiOrder_AppliesToReadAndWrite()
    {
        var o = await Run(Connect + """
            option ascii_order = BA
            hr[0..1]:ascii = "ABC"
            log "{hr[0..1]}|{hr[0..1]:ascii}"
            option ascii_order = AB
            log "{hr[0..1]:ascii}"
            """);
        Assert.Equal(new ushort[] { 0x4241, 0x0043 }, o.Fake.HoldingRegisters[0..2]);
        // BA 讀回 "ABC"；改成 AB 後讀同樣的暫存器：0x42 0x41 之後遇到 0x00 結束 → "BA"
        Assert.Equal(new[] { "[16961, 67]|ABC", "BA" }, o.Logs);
    }

    [Fact]
    public async Task Write_FunctionCodes()
    {
        var o = await Run(Connect + "hr[10]:ascii = \"Hi\"\nhr[20..22]:ascii = \"OK\"\noption write_mode = fc16\nhr[30]:ascii = \"Z\"");
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new[] { FC.WriteSingleRegister, FC.WriteMultipleRegisters, FC.WriteMultipleRegisters },
            o.Fake.Calls.Select(c => c.FunctionCode));
        Assert.Equal(0x4869, o.Fake.HoldingRegisters[10]);
        Assert.Equal(new ushort[] { 0x4F4B, 0, 0 }, o.Fake.HoldingRegisters[20..23]);
        Assert.Equal(0x5A00, o.Fake.HoldingRegisters[30]);
    }

    [Theory]
    [InlineData("hr[0..1]:ascii = \"ABCDE\"", RuntimeCodes.ValueOutOfRange, "超過範圍可放的 4 個")]
    [InlineData("hr[0..1]:ascii = \"溫度\"", RuntimeCodes.ValueOutOfRange, "可列印的 ASCII")]
    [InlineData("hr[0..1]:ascii = 1234", RuntimeCodes.TypeError, "只能寫入字串")]
    [InlineData("let s = hr[0..1]:ascii\nlet t = s + 1", RuntimeCodes.TypeError, "")]
    public async Task Errors(string body, string code, string message)
    {
        var o = await Run(Connect + body);
        Assert.Equal(FinishStatus.Failed, o.Result.Status);
        Assert.Equal(code, o.Result.Error!.Code);
        Assert.Contains(message, o.Result.Error.Message);
        Assert.DoesNotContain(o.Fake.Calls, c => c.FunctionCode is FC.WriteSingleRegister or FC.WriteMultipleRegisters);   // 不截斷、不寫入
    }

    [Fact]
    public async Task ReadCache_SeparatesAsciiFromNumbers()
    {
        var o = await Run(Connect + "log \"{hr[0..1]} {hr[0..1]:ascii} {hr[0..1]:ascii}\"", WithRegisters(0, 0x4142, 0x4300));
        Assert.Equal("[16706, 17152] ABC ABC", Assert.Single(o.Logs));
        Assert.Equal(2, o.Fake.CallsFor(FC.ReadHoldingRegisters).Count());   // 數值一次、ascii 一次（同一陳述句內共用）
    }
}
