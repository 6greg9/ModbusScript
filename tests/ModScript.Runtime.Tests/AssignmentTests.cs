using ModScript.Runtime;
using static ModScript.Runtime.Tests.TestHelpers;

namespace ModScript.Runtime.Tests;

/// <summary>指定陳述句 `x = …`（D-058）的執行期語意。</summary>
public class AssignmentTests
{
    [Fact]
    public async Task Assign_UpdatesOuterVariable_FromLoopAndIf()
    {
        var o = await Run("""
            connect tcp "127.0.0.1"
            let i = 0
            let found = -1
            loop {
                i = i + 1
                log "count: {i}"
                if i == 2 {
                    found = i * 10
                }
                if i >= 3 {
                    break
                }
                delay 1ms
            }
            hr[0] = found
            log "{i} {found}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["count: 1", "count: 2", "count: 3", "3 20"], o.Logs);
        Assert.Equal(20, o.Fake.HoldingRegisters[0]);
    }

    [Fact]
    public async Task Assign_SubParameter_AndCallResult()
    {
        var o = await Run("""
            connect tcp "127.0.0.1"
            sub twice(x) {
                x = x * 2
                return x
            }
            let n = 3
            n = twice(n)
            n = twice(n)
            log "{n}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["12"], o.Logs);
    }

    [Fact]
    public async Task Assign_ChangesType_LikeLet()
    {
        var o = await Run("""
            connect tcp "127.0.0.1"
            let v = 1
            v = "文字"
            log "{v}"
            """);
        Assert.Equal(FinishStatus.Completed, o.Result.Status);
        Assert.Equal(["文字"], o.Logs);
    }
}
