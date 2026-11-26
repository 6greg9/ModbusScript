using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime;
using ModScript.Ui.Core.Models;
using static ModScript.Ui.Tests.Events;

namespace ModScript.Ui.Tests;

/// <summary>GUI 彙整模型對 try / catch / retry 的處理（D-044）。</summary>
public class TryCatchModelTests
{
    private const string Script = """
        connect tcp "h"
        loop {
            try {
                hr[0] = 1
            } catch comm {
                delay 1s
                retry
            }
        }
        """;

    [Fact]
    public void Tracker_RetryCount_AndLoopChainInsideTryAndCatch()
    {
        var t = new LineStateTracker();
        t.Reset(ScriptParser.Parse(Script).Script);
        t.Apply(Started());
        t.Apply(Enter(4, 2));                 // try 區塊內：loop 第 3 圈
        Assert.Equal(3, t.LoopCountOf(2));
        t.Apply(Enter(6, 4));                 // catch 區塊內：loop 第 5 圈
        Assert.Equal(5, t.LoopCountOf(2));

        t.Apply(new TryRetried(TestSupport.At(0), TestSupport.L(3), 1));
        t.Apply(new TryRetried(TestSupport.At(0), TestSupport.L(3), 2));
        Assert.Equal(2, t.RetryCountOf(3));
        Assert.Null(t.RetryCountOf(2));

        t.Apply(new ScriptFinished(TestSupport.At(0), FinishStatus.Stopped, null, null));
        Assert.Null(t.RetryCountOf(3));       // 和迴圈圈數一樣在結束時清除
    }

    [Fact]
    public void OutputLog_ErrorCaught_IsWarning()
    {
        var log = new OutputLog();
        log.Apply(Started());
        var err = new Diagnostic(Severity.Error, "MS3103", "連線錯誤：FC06 連線已被對方關閉", TestSupport.L(4));
        log.Apply(new ErrorCaught(TestSupport.At(10), TestSupport.L(5), ErrorKind.Comm, err));
        var e = log.Entries[^1];
        Assert.Equal((OutputKind.Warning, 4), (e.Kind, e.Line!.Value));
        Assert.Equal("已攔截（第 5 行的 catch，類別 comm）：MS3103 連線錯誤：FC06 連線已被對方關閉", e.Message);
    }
}
