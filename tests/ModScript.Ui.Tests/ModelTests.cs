using ModScript.Language;
using ModScript.Runtime;
using ModScript.Runtime.Transport;
using ModScript.Ui.Core.Models;
using static ModScript.Ui.Tests.Events;

namespace ModScript.Ui.Tests;

public class LineStateTrackerTests
{
    private const string Script = """
        connect tcp "h"
        repeat 3 as i {
            loop {
                hr[i] = 1
                break
            }
        }
        wait hr[0] == 1
        """;

    private static LineStateTracker Tracker()
    {
        var t = new LineStateTracker();
        t.Reset(ScriptParser.Parse(Script).Script);
        return t;
    }

    [Fact]
    public void Statuses_FollowEvents()
    {
        var t = Tracker();
        t.Apply(Started());
        t.Apply(Enter(1));
        Assert.Equal((LineStatus.Running, 1), (t.StatusOf(1), t.CurrentLine));
        t.Apply(Exit(1));
        Assert.Equal(LineStatus.Done, t.StatusOf(1));
        t.Apply(Enter(8));
        t.Apply(Wait(8, 4, "0"));
        Assert.Equal(LineStatus.Waiting, t.StatusOf(8));
        Assert.Equal(new WaitInfo(4, "0"), t.WaitOf(8));
        t.Apply(Exit(8, LineResult.Failed));
        Assert.Equal(LineStatus.Failed, t.StatusOf(8));
        t.Apply(Exit(2, LineResult.Stopped));
        Assert.Equal(LineStatus.Stopped, t.StatusOf(2));
        Assert.Equal(LineStatus.None, t.StatusOf(5));
    }

    [Fact]
    public void LoopCounts_MapIterationsToLoopHeaders()
    {
        var t = Tracker();
        t.Apply(Enter(2));                 // repeat：外層沒有迴圈
        t.Apply(Enter(3, 1));              // loop 在 repeat 第 2 圈
        t.Apply(Enter(4, 1, 6));           // hr[i] = 1：repeat 第 2 圈、loop 第 7 圈
        Assert.Equal(2, t.LoopCountOf(2));
        Assert.Equal(7, t.LoopCountOf(3));
        Assert.Null(t.LoopCountOf(4));
    }

    [Fact]
    public void Paused_SetsPausedLine_UntilNextLineEntered()
    {
        var t = Tracker();
        var v = t.Version;
        t.Apply(new Paused(TestSupport.T0, TestSupport.L(4), PauseReason.Breakpoint));
        Assert.Equal((4, PauseReason.Breakpoint), (t.PausedLine, t.PauseReason));
        Assert.True(t.Version > v);
        t.Apply(Enter(4, 0, 0));
        Assert.Null(t.PausedLine);
        t.Apply(new ScriptFinished(TestSupport.T0, FinishStatus.Completed, null, null));
        Assert.Null(t.CurrentLine);
    }

    [Fact]
    public void Finished_KeepsOnlyFailedAndStopped()
    {
        var t = Tracker();
        t.Apply(Started());
        t.Apply(Enter(1)); t.Apply(Exit(1));                       // 完成
        t.Apply(Enter(2)); t.Apply(Enter(3, 0)); t.Apply(Enter(4, 0, 0));
        t.Apply(Exit(4, LineResult.Failed)); t.Apply(Exit(3, LineResult.Failed)); t.Apply(Exit(2, LineResult.Failed));
        t.Apply(Enter(8)); t.Apply(Wait(8, 3, "0")); t.Apply(Exit(8, LineResult.Stopped));
        Assert.Equal(1, t.LoopCountOf(2));

        var v = t.Version;
        t.Apply(new ScriptFinished(TestSupport.T0, FinishStatus.Failed, null, null));
        Assert.True(t.Version > v);
        Assert.Equal(LineStatus.None, t.StatusOf(1));                // 綠色清掉
        Assert.Equal(LineStatus.Failed, t.StatusOf(4));              // 紅色保留
        Assert.Equal(LineStatus.Stopped, t.StatusOf(8));             // 灰色保留
        Assert.Null(t.LoopCountOf(2));                               // 圈數清掉
        Assert.Null(t.WaitOf(8));                                    // wait 資訊清掉
    }

    [Fact]
    public void Finished_Completed_LeavesNothing()
    {
        var t = Tracker();
        t.Apply(Started());
        t.Apply(Enter(1)); t.Apply(Exit(1));
        t.Apply(Enter(2)); t.Apply(Enter(3, 0)); t.Apply(Exit(3)); t.Apply(Exit(2));
        t.Apply(new ScriptFinished(TestSupport.T0, FinishStatus.Completed, null, null));
        Assert.True(t.IsEmpty);
    }

    [Fact]
    public void IsEmpty_CoversEveryKindOfState()
    {
        var t = Tracker();
        Assert.True(t.IsEmpty);
        t.Apply(new Paused(TestSupport.T0, TestSupport.L(4), PauseReason.Step));
        Assert.False(t.IsEmpty);                     // 只有暫停位置也算有狀態
        t.Reset(null);
        t.Apply(Wait(8, 1, "0"));
        Assert.False(t.IsEmpty);
        t.Reset(null);
        Assert.True(t.IsEmpty);
    }

    [Fact]
    public void IgnoresFrames_WithoutBumpingVersion()
    {
        var t = Tracker();
        var v = t.Version;
        t.Apply(Tx(4, 0, 1, 2));
        Assert.Equal(v, t.Version);
    }
}

public class PacketLogTests
{
    private static PacketLog Log(int cap = 100) => new(cap) { LineText = l => $"line{l}" };

    [Fact]
    public void GroupsByLineExecution_PairsTxRx()
    {
        var log = Log();
        log.Apply(Started());
        log.Apply(Enter(3));
        log.Apply(Tx(3, 10, 1));
        log.Apply(Rx(3, 13, 2));
        log.Apply(Tx(3, 14, 3));
        log.Apply(Rx(3, 15, 4));
        log.Apply(Enter(3));               // 同一行再次執行 → 新群組
        log.Apply(Tx(3, 20, 5));
        log.Apply(Rx(3, 21, 6));
        log.Apply(Tx(9, 22, 7));           // 沒有 LineEntered 但行號不同（while 條件）→ 新群組
        Assert.Equal(new[] { 3, 3, 9 }, log.Groups.Select(g => g.Line));
        var first = log.Groups[0];
        Assert.Equal("line3", first.LineText);
        Assert.Equal(2, first.Transactions.Count);
        Assert.Equal(new byte[] { 2 }, first.Transactions[0].Rx);
        Assert.Equal("3 ms", first.Transactions[0].ElapsedText);
        Assert.Equal("0.010s", first.TimeText);
        Assert.Null(log.Groups[2].Transactions[0].Rx);
        Assert.Equal(4, log.Count);
    }

    [Fact]
    public void Wait_CollapsesPolls_KeepsLastHistory()
    {
        var log = Log();
        log.Apply(Enter(7));
        for (int i = 1; i <= 30; i++)
        {
            log.Apply(Tx(7, i, 1));
            log.Apply(Rx(7, i, 2));
            log.Apply(Wait(7, i, i == 30 ? "1" : "0"));
        }
        var g = Assert.Single(log.Groups);
        Assert.True(g.IsWait);
        Assert.False(g.ShowTransactions);       // 預設收合
        Assert.Equal("×30，最後值 1", g.Summary);
        Assert.Equal(PacketLog.WaitHistory, g.Transactions.Count);
        Assert.Equal(30, log.TotalTransactions);
        Assert.Equal(PacketLog.WaitHistory, log.Count);
        g.IsExpanded = true;
        Assert.True(g.ShowTransactions);
    }

    [Fact]
    public void RingBuffer_DropsOldestTransactionsAndEmptyGroups()
    {
        var log = Log(cap: 5);
        for (int line = 1; line <= 4; line++)
        {
            log.Apply(Enter(line));
            log.Apply(Tx(line, line, 1));
            log.Apply(Rx(line, line, 2));
            log.Apply(Tx(line, line, 3));
            log.Apply(Rx(line, line, 4));
        }
        Assert.Equal(5, log.Count);
        Assert.Equal(8, log.TotalTransactions);
        Assert.Equal(new[] { 2, 3, 4 }, log.Groups.Select(g => g.Line));
        Assert.Single(log.Groups[0].Transactions);
    }

    [Fact]
    public void ExceptionResponse_IsFlagged_TcpAndRtu()
    {
        var log = Log();
        log.Apply(Enter(2));
        log.Apply(Tx(2, 0, ModbusFrames.TcpAdu(1, 1, ModbusFrames.ReadRequest(3, 0, 1))));
        log.Apply(Rx(2, 1, ModbusFrames.TcpAdu(1, 1, ModbusFrames.ExceptionResponse(3, 2))));
        Assert.True(log.Groups[0].Transactions[0].IsException);
        Assert.True(log.Groups[0].HasException);

        log.Apply(Enter(3));
        log.Apply(Tx(3, 2, ModbusFrames.RtuAdu(1, ModbusFrames.ReadRequest(3, 0, 1))));
        log.Apply(Rx(3, 3, ModbusFrames.RtuAdu(1, ModbusFrames.ReadRegistersResponse(3, [5]))));
        Assert.False(log.Groups[1].Transactions[0].IsException);
        log.Apply(Tx(3, 4, ModbusFrames.RtuAdu(1, ModbusFrames.ReadRequest(3, 0, 1))));
        log.Apply(Rx(3, 5, ModbusFrames.RtuAdu(1, ModbusFrames.ExceptionResponse(3, 2))));
        Assert.True(log.Groups[1].Transactions[1].IsException);
    }

    [Fact]
    public void Clear_ResetsEverything()
    {
        var log = Log();
        log.Apply(Tx(1, 0, 1));
        log.Clear();
        Assert.Empty(log.Groups);
        Assert.Equal((0, 0L), (log.Count, log.TotalTransactions));
    }
}

public class OutputLogTests
{
    [Fact]
    public void Apply_LogsAndFinishSummary()
    {
        var log = new OutputLog();
        log.Apply(Started());
        log.Apply(new LogEmitted(TestSupport.At(1500), TestSupport.L(4), "hello"));
        var err = new Diagnostic(Severity.Error, "MS3002", "門沒關", TestSupport.L(9));
        var finErr = new Diagnostic(Severity.Error, "MS3301", "finally 超過時間上限", TestSupport.L(12));
        log.Apply(new ScriptFinished(TestSupport.At(2000), FinishStatus.Failed, err,
            new FinallyResult(FinallyStatus.TimedOut, finErr, TimeSpan.FromSeconds(5))));
        Assert.Equal(new[] { "開始執行", "hello", "失敗：MS3002 門沒關", "finally 逾時：MS3301 finally 超過時間上限" },
            log.Entries.Select(e => e.Message));
        Assert.Equal(("1.500s", "L4", OutputKind.Log), (log.Entries[1].TimeText, log.Entries[1].LineText, log.Entries[1].Kind));
        Assert.Equal((OutputKind.Error, 9), (log.Entries[2].Kind, log.Entries[2].Line!.Value));
    }

    [Fact]
    public void RingBuffer()
    {
        var log = new OutputLog(capacity: 3);
        for (int i = 0; i < 5; i++) log.Add(OutputKind.Log, i.ToString());
        Assert.Equal(new[] { "2", "3", "4" }, log.Entries.Select(e => e.Message));
        Assert.Equal(2, log.DroppedCount);
    }
}

/// <summary>跑完後看得出 finally 有執行（主程式失敗時，編輯器只剩紅行，容易誤以為 finally 沒跑）。</summary>
public class FinallyVisibilityTests
{
    [Fact]
    public void OutputLog_ReportsFinallyCompleted()
    {
        var log = new OutputLog();
        log.Apply(Started());
        var err = new Diagnostic(Severity.Error, "MS3002", "設定值沒有寫進去", TestSupport.L(3));
        log.Apply(new ScriptFinished(TestSupport.At(500), FinishStatus.Failed, err,
            new FinallyResult(FinallyStatus.Completed, null, TimeSpan.FromMilliseconds(12.4))));
        Assert.Equal(new[] { "開始執行", "失敗：MS3002 設定值沒有寫進去", "finally 完成（12 ms）" }, log.Entries.Select(e => e.Message));
        Assert.Equal(OutputKind.Info, log.Entries[^1].Kind);

        // 沒有 finally 的 script 不會多一筆
        var plain = new OutputLog();
        plain.Apply(Started());
        plain.Apply(new ScriptFinished(TestSupport.At(10), FinishStatus.Completed, null, null));
        Assert.Equal(new[] { "開始執行", "完成" }, plain.Entries.Select(e => e.Message));
    }
}
