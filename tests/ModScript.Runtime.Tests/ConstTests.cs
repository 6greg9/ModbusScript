using ModScript.Runtime;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>全域常數 `const`（D-055）的執行期語意。</summary>
public class ConstTests
{
    [Fact]
    public async Task Constants_UsableInMain_Subs_Finally_AndInterpolation()
    {
        var o = await Run("""
            const BASE = 100
            const MODE_RUN = 2
            const SETTLE = 5ms
            const NAME = "爐 A"
            connect tcp "127.0.0.1"
            sub start(mode) {
                hr[BASE] = mode
                delay SETTLE
            }
            start(MODE_RUN)
            log "{NAME} {hr[BASE]}"
            finally {
                hr[BASE + 1] = MODE_RUN + 1
            }
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["爐 A 2"], o.Logs);
        Assert.Equal(2, o.Fake.HoldingRegisters[100]);
        Assert.Equal(3, o.Fake.HoldingRegisters[101]);
    }

    [Fact]
    public async Task ArrayConst_WritesRange_AndCompares()
    {
        var o = await Run("""
            const N = 3
            const DEFAULTS = [10, 20, N * 10]
            connect tcp "127.0.0.1"
            hr[0..2] = DEFAULTS
            expect hr[0..2] == DEFAULTS
            log "{DEFAULTS}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(new ushort[] { 10, 20, 30 }, o.Fake.HoldingRegisters[0..3]);
        Assert.Equal(["[10, 20, 30]"], o.Logs);
    }

    [Fact]
    public async Task ConstDeclaredAfterUse_IsAlreadyEvaluated()
    {
        var o = await Run(Connect + "hr[0] = LATE\nconst LATE = 7\n");
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(7, o.Fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task ConstLines_HaveNoLineEvents_AndCannotBreak()
    {
        var control = new ExecutionControl();
        control.SetBreakpoint(1);                                 // const 行：不會停
        var o = await Run("const A = 1\n" + Connect + "hr[0] = A\n", control: control);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.DoesNotContain(o.Events, e => e is LineEntered l && l.Span.StartLine == 1);
        Assert.DoesNotContain(o.Events, e => e is Paused);
        Assert.Contains(o.Events, e => e is LineEntered l && l.Span.StartLine == 3);
    }

    [Fact]
    public async Task SubCombinesParamAndConst()
    {
        var o = await Run("""
            const LIMIT = 5
            connect tcp "127.0.0.1"
            sub f(x) {
                let y = x + LIMIT
                hr[0] = y
            }
            f(1)
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(6, o.Fake.HoldingRegisters[0]);
    }
}
