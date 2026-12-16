namespace WinMcp.Util;

/// <summary>An error reported to the agent as a tool error with a machine-readable code.</summary>
public sealed class ToolError : Exception
{
    public string Code { get; }
    public ToolError(string code, string message) : base(message) { Code = code; }
    public override string ToString() => $"ERROR {Code}: {Message}";
}

public static class ErrorCodes
{
    public const string UnknownId = "UNKNOWN_ID";
    public const string StaleElement = "STALE_ELEMENT";
    public const string WindowClosed = "WINDOW_CLOSED";
    public const string WindowNotFound = "WINDOW_NOT_FOUND";
    public const string Elevated = "ELEVATED_TARGET";
    public const string FocusFailed = "FOCUS_FAILED";
    public const string Paused = "AUTOMATION_STOPPED";
    public const string Declined = "DECLINED";
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string NotSupported = "NOT_SUPPORTED";
    public const string Timeout = "TIMEOUT";
    public const string Failed = "FAILED";
    public const string NotFound = "NOT_FOUND";
}
