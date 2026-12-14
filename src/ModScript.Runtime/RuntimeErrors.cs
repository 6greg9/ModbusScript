using ModScript.Language;
using ModScript.Language.Ast;

namespace ModScript.Runtime;

/// <summary>執行期錯誤代碼（MS3xxx，見 docs/decisions.md D-008）。</summary>
public static class RuntimeCodes
{
    public const string Fail = "MS3001";
    public const string ExpectFailed = "MS3002";
    public const string WaitTimeout = "MS3003";
    public const string WhileTimeout = "MS3004";
    public const string ModbusException = "MS3101";
    public const string ModbusTimeout = "MS3102";
    public const string ConnectionError = "MS3103";
    public const string NotConnected = "MS3104";
    public const string TypeError = "MS3201";
    public const string ValueOutOfRange = "MS3202";
    public const string ArithmeticError = "MS3203";
    public const string AddressError = "MS3204";
    public const string ReadOnlySpace = "MS3205";
    public const string UndefinedVariable = "MS3206";
    public const string LinkSettingsMismatch = "MS3207";
    public const string MissingReturnValue = "MS3208";
    public const string FinallyTimeout = "MS3301";
    public const string Internal = "MS3999";

    /// <summary>
    /// 執行期代碼所屬的 catch 類別（D-044）。MS3301 在結構上無法攔截，回傳 null。
    /// 新增代碼時要同時決定類別，並更新 docs/decisions.md 與 diagnostics.md。
    /// </summary>
    public static ErrorKind? KindOf(string code) => code switch
    {
        Fail => ErrorKind.Fail,
        ExpectFailed or WaitTimeout or WhileTimeout => ErrorKind.Check,
        ModbusException => ErrorKind.Modbus,
        ModbusTimeout or ConnectionError or NotConnected => ErrorKind.Comm,
        TypeError or ValueOutOfRange or ArithmeticError or AddressError or ReadOnlySpace or UndefinedVariable
            or LinkSettingsMismatch or MissingReturnValue => ErrorKind.Script,
        Internal => ErrorKind.Internal,
        _ => null,
    };
}

/// <summary>Modbus 錯誤的 Diagnostic，另外帶功能碼與 exception code。</summary>
public sealed record ModbusDiagnostic(
    Severity Severity, string Code, string Message, SourceSpan Span,
    byte FunctionCode, byte? ExceptionCode)
    : Diagnostic(Severity, Code, Message, Span);

/// <summary>讓 script 以 Failed 結束的錯誤。</summary>
public sealed class ScriptFailureException(Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    /// <summary>錯誤內容。離開副程式時 Interpreter 會補上呼叫路徑（D-051）。</summary>
    public Diagnostic Diagnostic { get; internal set; } = diagnostic;

    /// <summary>發生錯誤的 Modbus 交易所屬的裝置名稱（catch 的 error_device，D-049）；預設裝置或與裝置無關時為 null。</summary>
    public string? Device { get; init; }

    /// <summary>MS3103 時要關閉的連線（Interpreter 內部使用）。</summary>
    internal object? Link { get; init; }

    public static ScriptFailureException At(SourceSpan span, string code, string message) =>
        new(new Diagnostic(Severity.Error, code, message, span));
}
