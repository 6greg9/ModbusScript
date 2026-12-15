namespace ModScript.Language;

/// <summary>
/// 原始碼位置。行、列皆為 1-based；EndCol 為結束字元的下一欄（exclusive）。
/// </summary>
public readonly record struct SourceSpan(int StartLine, int StartCol, int EndLine, int EndCol)
{
    public static readonly SourceSpan None = new(0, 0, 0, 0);

    public static SourceSpan Union(SourceSpan a, SourceSpan b)
    {
        var (sl, sc) = (a.StartLine, a.StartCol) .CompareTo((b.StartLine, b.StartCol)) <= 0
            ? (a.StartLine, a.StartCol) : (b.StartLine, b.StartCol);
        var (el, ec) = (a.EndLine, a.EndCol).CompareTo((b.EndLine, b.EndCol)) >= 0
            ? (a.EndLine, a.EndCol) : (b.EndLine, b.EndCol);
        return new SourceSpan(sl, sc, el, ec);
    }

    public override string ToString() => $"{StartLine}:{StartCol}-{EndLine}:{EndCol}";
}

public enum Severity { Error, Warning, Info }

/// <summary>執行期錯誤的呼叫路徑中的一層（D-051）：呼叫的副程式名稱與呼叫那一行。</summary>
public sealed record CallFrame(string Name, SourceSpan CallSite)
{
    /// <summary>呼叫路徑的文字，例如「第 18 行 start_inverter → 第 5 行 ramp」。</summary>
    public static string Describe(IReadOnlyList<CallFrame> stack) =>
        string.Join(" → ", stack.Select(f => $"第 {f.CallSite.StartLine} 行 {f.Name}"));
}

public record Diagnostic(Severity Severity, string Code, string Message, SourceSpan Span)
{
    public bool IsError => Severity == Severity.Error;

    /// <summary>
    /// 執行期錯誤發生在副程式內時的呼叫路徑，由外到內（D-051）；主程式內的錯誤與靜態檢查為空。
    /// 預設值是共用的空陣列，不影響 record 的相等比較。
    /// </summary>
    public IReadOnlyList<CallFrame> CallStack { get; init; } = Array.Empty<CallFrame>();

    public override string ToString()
    {
        var sev = Severity switch { Severity.Error => "error", Severity.Warning => "warning", _ => "info" };
        return $"({Span.StartLine},{Span.StartCol}): {sev} {Code}: {Message}";
    }
}

/// <summary>靜態檢查與語法錯誤代碼（SPEC 第 7 節，另見 docs/decisions.md）。</summary>
public static class DiagnosticCodes
{
    public const string SyntaxError = "MS1001";
    public const string UndeclaredVariable = "MS1101";
    public const string WriteToReadOnly = "MS1102";
    public const string ModifierOnBitSpace = "MS1103";
    public const string BitIndexOutOfRange = "MS1104";
    public const string InvalidRange = "MS1105";
    public const string RangeNotMultipleOfType = "MS1106";
    public const string BreakOutsideLoop = "MS1107";
    public const string ModbusBeforeConnect = "MS1108";
    public const string NotDuration = "MS1109";
    public const string InvalidOption = "MS1110";
    public const string InvalidInFinally = "MS1111";
    public const string InvalidConnectOption = "MS1112";
    public const string InvalidModifierCombination = "MS1113";
    public const string AssignToErrorVariable = "MS1114";
    public const string InvalidCatchKind = "MS1115";
    public const string RetryOutsideCatch = "MS1116";
    public const string InvalidDeviceName = "MS1117";
    public const string NoDefaultDevice = "MS1118";
    public const string LinkSettingsMismatch = "MS1119";
    public const string InvalidSubName = "MS1120";
    public const string CallNotAllowedHere = "MS1121";
    public const string InvalidDeviceParam = "MS1122";
    public const string InvalidReturn = "MS1123";
    public const string RecursiveCall = "MS1124";
    public const string InvalidInSub = "MS1125";
    /// <summary>`wait … for T timeout U`：T 比 U 長，永遠不會成功（D-052）。</summary>
    public const string HoldLongerThanTimeout = "MS1126";
    /// <summary>const 的位置、名稱或值無效（D-055）。</summary>
    public const string InvalidConst = "MS1127";
    /// <summary>let / repeat … as 指定常數（D-055）。</summary>
    public const string AssignToConst = "MS1128";
    public const string WhileTrue = "MS2001";
    public const string LoopWithoutBlocking = "MS2002";
    public const string UnusedVariable = "MS2003";
    public const string RetryWithoutDelay = "MS2004";
    public const string UnusedSub = "MS2005";
}
