using ModScript.Language;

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
    public const string FinallyTimeout = "MS3301";
    public const string Internal = "MS3999";
}

/// <summary>Modbus 錯誤的 Diagnostic，另外帶功能碼與 exception code。</summary>
public sealed record ModbusDiagnostic(
    Severity Severity, string Code, string Message, SourceSpan Span,
    byte FunctionCode, byte? ExceptionCode)
    : Diagnostic(Severity, Code, Message, Span);

/// <summary>讓 script 以 Failed 結束的錯誤。</summary>
public sealed class ScriptFailureException(Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    public Diagnostic Diagnostic { get; } = diagnostic;

    public static ScriptFailureException At(SourceSpan span, string code, string message) =>
        new(new Diagnostic(Severity.Error, code, message, span));
}
