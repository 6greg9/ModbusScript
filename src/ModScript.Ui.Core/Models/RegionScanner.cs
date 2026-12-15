namespace ModScript.Ui.Core.Models;

/// <summary>
/// 一段可摺疊的 #region（D-057）。行號、欄號從 1 開始；<see cref="StartColumn"/> 是標記開頭（# 或 //）所在的欄。
/// </summary>
public sealed record RegionInfo(int StartLine, int StartColumn, int EndLine, string? Name)
{
    /// <summary>摺起來時顯示的文字：區段名稱，沒有名稱時為「#region」。</summary>
    public string Title => Name ?? "#region";
}

/// <summary>
/// 找出 script 裡的 #region / #endregion（D-057）。標記是一般的註解，語言本身不認得它們：
/// 一行去掉前面的空白後是 <c>#region 名稱</c> 或 <c>// #region 名稱</c>，結束是 <c>#endregion</c> 或 <c>// #endregion</c>。
/// 可以巢狀；沒有配對的標記忽略，不產生區段。字串不能跨行，所以這樣的行一定是註解。
/// </summary>
public static class RegionScanner
{
    private enum Marker { None, Region, EndRegion }

    public static IReadOnlyList<RegionInfo> Scan(string text)
    {
        var regions = new List<RegionInfo>();
        var open = new Stack<(int Line, int Column, string? Name)>();
        int lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.TrimEnd('\r');
            var (marker, column, name) = Parse(line);
            if (marker == Marker.Region) open.Push((lineNo, column, name));
            else if (marker == Marker.EndRegion && open.TryPop(out var start) && start.Line < lineNo)
                regions.Add(new RegionInfo(start.Line, start.Column, lineNo, start.Name));
        }
        regions.Sort((a, b) => a.StartLine.CompareTo(b.StartLine));
        return regions;
    }

    private static (Marker, int Column, string? Name) Parse(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        int column = i + 1;
        var rest = line.AsSpan(i);
        if (rest.StartsWith("//"))
        {
            rest = rest[2..].TrimStart(" \t");
        }
        if (!rest.StartsWith("#")) return (Marker.None, 0, null);
        rest = rest[1..];
        foreach (var (word, marker) in new[] { ("endregion", Marker.EndRegion), ("region", Marker.Region) })
        {
            if (!rest.StartsWith(word, StringComparison.Ordinal)) continue;
            var after = rest[word.Length..];
            if (after.Length > 0 && after[0] is not (' ' or '\t')) return (Marker.None, 0, null);   // #regions、#region1 不算
            var name = after.Trim().ToString();
            return (marker, column, name.Length == 0 ? null : name);
        }
        return (Marker.None, 0, null);
    }
}
