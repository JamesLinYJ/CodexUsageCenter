// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 隐私安全的运行诊断事件
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassDiagnostics.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：以显式订阅方式发布渲染诊断；默认关闭且不持有文件路径，并在跨线程交付前移除本机标识。

namespace LiquidGlass.WinUI3;

using System.Text.RegularExpressions;

/// <summary>Specifies which diagnostic events are delivered to an opt-in sink.</summary>
public enum LiquidGlassDiagnosticLevel
{
    /// <summary>Disables diagnostic event creation and delivery.</summary>
    Off = 0,

    /// <summary>Delivers failures that carry an exception.</summary>
    Error = 1,

    /// <summary>Delivers failures and renderer lifecycle information.</summary>
    Information = 2
}

/// <summary>
/// Represents one privacy-filtered diagnostic event emitted by the component.
/// </summary>
public sealed class LiquidGlassDiagnosticEvent
{
    internal LiquidGlassDiagnosticEvent(
        DateTimeOffset timestamp,
        LiquidGlassDiagnosticLevel level,
        string area,
        string message,
        string? exceptionType,
        int? errorCode)
    {
        Timestamp = timestamp;
        Level = level;
        Area = area;
        Message = message;
        ExceptionType = exceptionType;
        ErrorCode = errorCode;
    }

    /// <summary>Gets the UTC time at which the event was created.</summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>Gets the severity of the event.</summary>
    public LiquidGlassDiagnosticLevel Level { get; }

    /// <summary>Gets the component area that emitted the event.</summary>
    public string Area { get; }

    /// <summary>Gets the privacy-filtered event description.</summary>
    public string Message { get; }

    /// <summary>
    /// Gets the short exception type name, or <see langword="null"/> when the
    /// event does not represent an exception.
    /// </summary>
    public string? ExceptionType { get; }

    /// <summary>
    /// Gets the platform error code, or <see langword="null"/> when the event
    /// does not represent an exception.
    /// </summary>
    public int? ErrorCode { get; }
}

/// <summary>
/// Controls opt-in, best-effort component diagnostics. Diagnostics are
/// disabled by default and the component never creates a log file itself.
/// </summary>
public static class LiquidGlassDiagnostics
{
    private const string RedactedMachineValue = "<本机信息>";
    private const string RedactedPath = "<本地路径>";
    private static readonly Regex LabeledMachineValuePattern = new(
        @"\b(Adapter|Display|PID|TID|ProcessId|ThreadId)\s*=\s*[^，,;；。\r\n]*",
        RegexOptions.Compiled |
        RegexOptions.CultureInvariant |
        RegexOptions.IgnoreCase);
    private static readonly Regex AbsoluteWindowsPathPattern = new(
        @"(?:(?:file:///)?[A-Z]:[\\/]|\\\\)[^'""<>\r\n]*",
        RegexOptions.Compiled |
        RegexOptions.CultureInvariant |
        RegexOptions.IgnoreCase);
    private static readonly string[] SensitiveEnvironmentValues =
        GetSensitiveEnvironmentValues();
    private static Configuration _configuration = Configuration.Disabled;

    /// <summary>
    /// Gets the currently configured diagnostic level. The default is
    /// <see cref="LiquidGlassDiagnosticLevel.Off"/>.
    /// </summary>
    public static LiquidGlassDiagnosticLevel Level =>
        Volatile.Read(ref _configuration).Level;

    /// <summary>
    /// Replaces the process-wide diagnostic sink. The sink can be called
    /// concurrently and should return quickly. The component filters local
    /// paths and machine identifiers before invoking it.
    /// </summary>
    /// <param name="level">The most detailed event level to deliver.</param>
    /// <param name="sink">
    /// The application-owned event sink. It is held until the next
    /// configuration change or a call to <see cref="Disable"/>.
    /// </param>
    public static void Configure(
        LiquidGlassDiagnosticLevel level,
        Action<LiquidGlassDiagnosticEvent> sink)
    {
        if (!Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(
                nameof(level),
                level,
                "The diagnostic level is not defined.");
        }

        if (level == LiquidGlassDiagnosticLevel.Off)
        {
            Disable();
            return;
        }

        ArgumentNullException.ThrowIfNull(sink);
        Volatile.Write(
            ref _configuration,
            new Configuration(level, sink));
    }

    /// <summary>
    /// Disables diagnostics and releases the configured sink. An invocation
    /// already in progress can finish before this method returns.
    /// </summary>
    public static void Disable()
    {
        Volatile.Write(
            ref _configuration,
            Configuration.Disabled);
    }

    internal static void Write(
        string area,
        string message,
        Exception? exception = null)
    {
        Configuration configuration =
            Volatile.Read(ref _configuration);
        LiquidGlassDiagnosticLevel eventLevel =
            exception is null
                ? LiquidGlassDiagnosticLevel.Information
                : LiquidGlassDiagnosticLevel.Error;
        if (configuration.Level == LiquidGlassDiagnosticLevel.Off ||
            eventLevel > configuration.Level ||
            configuration.Sink is null)
        {
            return;
        }

        try
        {
            string exceptionMessage = exception is null
                ? string.Empty
                : $" {exception.Message}";
            configuration.Sink(
                new LiquidGlassDiagnosticEvent(
                    DateTimeOffset.UtcNow,
                    eventLevel,
                    Sanitize(area),
                    Sanitize(message + exceptionMessage),
                    exception?.GetType().Name,
                    exception?.HResult));
        }
        catch
        {
            // Diagnostics must never interrupt rendering.
        }
    }

    private static string Sanitize(string value)
    {
        string sanitized = value;
        foreach (string sensitiveValue in SensitiveEnvironmentValues)
        {
            sanitized = sanitized.Replace(
                sensitiveValue,
                RedactedMachineValue,
                StringComparison.OrdinalIgnoreCase);
        }

        sanitized = LabeledMachineValuePattern.Replace(
            sanitized,
            "$1=<已删除>");
        sanitized = AbsoluteWindowsPathPattern.Replace(
            sanitized,
            RedactedPath);
        return sanitized.ReplaceLineEndings(" ");
    }

    private static string[] GetSensitiveEnvironmentValues()
    {
        string temporaryDirectory = Path.GetTempPath().TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string[] candidates =
        [
            Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            temporaryDirectory,
            Environment.UserName,
            Environment.UserDomainName,
            Environment.MachineName
        ];

        return candidates
            .Where(value => value.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length)
            .ToArray();
    }

    private sealed class Configuration
    {
        internal static Configuration Disabled { get; } =
            new(LiquidGlassDiagnosticLevel.Off, null);

        internal Configuration(
            LiquidGlassDiagnosticLevel level,
            Action<LiquidGlassDiagnosticEvent>? sink)
        {
            Level = level;
            Sink = sink;
        }

        internal LiquidGlassDiagnosticLevel Level { get; }

        internal Action<LiquidGlassDiagnosticEvent>? Sink { get; }
    }
}
