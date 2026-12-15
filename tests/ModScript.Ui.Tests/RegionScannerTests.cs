using ModScript.Ui.Core.Models;

namespace ModScript.Ui.Tests;

/// <summary>#region / #endregion 的掃描（D-057）。</summary>
public class RegionScannerTests
{
    [Fact]
    public void Basic_NameLinesAndColumn()
    {
        var r = Assert.Single(RegionScanner.Scan("connect tcp \"x\"\n#region 初始化\nhr[0] = 1\n#endregion\n"));
        Assert.Equal(new RegionInfo(2, 1, 4, "初始化"), r);
        Assert.Equal("初始化", r.Title);
    }

    [Theory]
    [InlineData("// #region 步驟 A", "步驟 A")]
    [InlineData("//#region 步驟 A", "步驟 A")]
    [InlineData("#region   步驟 A  ", "步驟 A")]
    [InlineData("#region", null)]
    [InlineData("#region\t", null)]
    public void MarkerForms(string start, string? name)
    {
        var r = Assert.Single(RegionScanner.Scan($"{start}\nlog \"a\"\n// #endregion 步驟 A\n"));
        Assert.Equal(name, r.Name);
        Assert.Equal(name ?? "#region", r.Title);
        Assert.Equal(3, r.EndLine);
    }

    [Fact]
    public void Indented_ColumnIsMarkerStart_CrLf()
    {
        var r = Assert.Single(RegionScanner.Scan("loop {\r\n    #region 內層\r\n    log \"a\"\r\n    #endregion\r\n}\r\n"));
        Assert.Equal(new RegionInfo(2, 5, 4, "內層"), r);
    }

    [Fact]
    public void Nested_SortedByStart()
    {
        var text = "#region 外\n#region 內\nlog \"a\"\n#endregion\n#endregion\n";
        Assert.Equal([new RegionInfo(1, 1, 5, "外"), new RegionInfo(2, 1, 4, "內")], RegionScanner.Scan(text));
    }

    [Theory]
    [InlineData("#endregion\nlog \"a\"\n")]                       // 只有結束
    [InlineData("#region a\nlog \"a\"\n")]                          // 只有開始
    [InlineData("#regions\nlog \"a\"\n#endregion\n")]               // 不是標記
    [InlineData("#region1\nlog \"a\"\n#endregion\n")]
    [InlineData("log \"#region\"\nlog \"a\"\n#endregion\n")]         // 字串裡的文字
    [InlineData("hr[0] = 1 // #region\nlog \"a\"\n#endregion\n")]   // 行尾註解不算
    public void Unmatched_OrNotMarkers_NoRegion(string text) => Assert.Empty(RegionScanner.Scan(text));

    [Fact]
    public void ExtraEndRegion_IgnoredAfterPairs()
    {
        var r = Assert.Single(RegionScanner.Scan("#region a\nlog \"a\"\n#endregion\n#endregion\n"));
        Assert.Equal(3, r.EndLine);
    }
}
