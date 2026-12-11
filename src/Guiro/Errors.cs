using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Guiro
{
    /// <summary>Error codes of contracts.md §6 and the SDK's own codes of §11.4.</summary>
    public enum GuiroErrorCode
    {
        /// <summary>A code this SDK does not know (a newer server). <see cref="GuiroException.Code"/> holds it.</summary>
        Unknown = 0,
        /// <summary><c>internal</c>: unexpected error in guiro.</summary>
        Internal,
        /// <summary><c>usage</c>: bad arguments or selector syntax.</summary>
        Usage,
        /// <summary><c>not_found</c>: the selector matched nothing.</summary>
        NotFound,
        /// <summary><c>ambiguous</c>: an action needs one element and the selector matched several.</summary>
        Ambiguous,
        /// <summary><c>unsupported</c>: the OS or desktop does not offer the needed API.</summary>
        Unsupported,
        /// <summary><c>permission_denied</c>: the OS refused; <see cref="GuiroException.Fix"/> says what to enable.</summary>
        PermissionDenied,
        /// <summary><c>timeout</c>: a wait or an action did not succeed in time; see <see cref="GuiroException.Cause"/>.</summary>
        Timeout,
        /// <summary><c>stale</c>: the element no longer exists.</summary>
        Stale,
        /// <summary><c>disabled</c>: the element is disabled; the action was not performed.</summary>
        Disabled,
        /// <summary><c>port_in_use</c>: the port is taken by another program.</summary>
        PortInUse,
        /// <summary><c>forbidden</c>: no or wrong token, a browser <c>Origin</c>, or a foreign <c>Host</c>.</summary>
        Forbidden,
        /// <summary><c>not_running</c>: no guiro answers at the address.</summary>
        NotRunning,
        /// <summary><c>protocol_mismatch</c>: the server speaks another protocol version than this SDK.</summary>
        ProtocolMismatch,
        /// <summary><c>server_start_failed</c>: <c>guiro serve</c> did not start.</summary>
        ServerStartFailed,
        /// <summary><c>binary_not_found</c>: no guiro binary and downloading is off or impossible.</summary>
        BinaryNotFound,
        /// <summary><c>download_failed</c>: network, HTTP status or checksum failure while downloading guiro.</summary>
        DownloadFailed,
    }

    /// <summary>
    /// An error from guiro or from this SDK (contracts.md §6, §11.4). <see cref="Exception.Message"/>
    /// carries the message, the fix and the candidates, so a failing test explains itself.
    /// </summary>
    public class GuiroException : Exception
    {
        /// <summary>Creates an error.</summary>
        public GuiroException(string code, string message, string? fix = null, IReadOnlyList<string>? candidates = null,
            GuiroException? cause = null, int? httpStatus = null, Exception? innerException = null)
            : base(Format(code, message, fix, candidates, cause), innerException ?? cause)
        {
            Code = code;
            ErrorCode = ParseCode(code);
            Detail = message;
            Fix = fix;
            Candidates = candidates ?? Array.Empty<string>();
            Cause = cause;
            HttpStatus = httpStatus;
        }

        /// <summary>The code as the server sent it: <c>not_found</c>, <c>timeout</c>, …</summary>
        public string Code { get; }

        /// <summary>The code as an enum; <see cref="GuiroErrorCode.Unknown"/> for codes this SDK does not know.</summary>
        public GuiroErrorCode ErrorCode { get; }

        /// <summary>The server's <c>message</c> alone, without fix and candidates.</summary>
        public string Detail { get; }

        /// <summary>What to do about it, when guiro knows.</summary>
        public string? Fix { get; }

        /// <summary>For <c>ambiguous</c>: paths (contracts.md §5) of every match.</summary>
        public IReadOnlyList<string> Candidates { get; }

        /// <summary>For <c>timeout</c>: the last error before time ran out.</summary>
        public GuiroException? Cause { get; }

        /// <summary>The HTTP status, when the error came from the server.</summary>
        public int? HttpStatus { get; }

        /// <summary>Maps a §6 / §11.4 code to the enum.</summary>
        public static GuiroErrorCode ParseCode(string code) => code switch
        {
            "internal" => GuiroErrorCode.Internal,
            "usage" => GuiroErrorCode.Usage,
            "not_found" => GuiroErrorCode.NotFound,
            "ambiguous" => GuiroErrorCode.Ambiguous,
            "unsupported" => GuiroErrorCode.Unsupported,
            "permission_denied" => GuiroErrorCode.PermissionDenied,
            "timeout" => GuiroErrorCode.Timeout,
            "stale" => GuiroErrorCode.Stale,
            "disabled" => GuiroErrorCode.Disabled,
            "port_in_use" => GuiroErrorCode.PortInUse,
            "forbidden" => GuiroErrorCode.Forbidden,
            "not_running" => GuiroErrorCode.NotRunning,
            "protocol_mismatch" => GuiroErrorCode.ProtocolMismatch,
            "server_start_failed" => GuiroErrorCode.ServerStartFailed,
            "binary_not_found" => GuiroErrorCode.BinaryNotFound,
            "download_failed" => GuiroErrorCode.DownloadFailed,
            _ => GuiroErrorCode.Unknown,
        };

        /// <summary>Builds the typed exception for an error body of §6.</summary>
        public static GuiroException FromJson(JsonElement body, int? httpStatus = null)
        {
            var code = Str(body, "error") ?? "internal";
            var message = Str(body, "message") ?? code;
            var fix = Str(body, "fix");
            var candidates = new List<string>();
            if (body.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in c.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) candidates.Add(item.GetString()!);
                }
            }
            GuiroException? cause = null;
            if (body.TryGetProperty("cause", out var causeBody) && causeBody.ValueKind == JsonValueKind.Object)
            {
                cause = FromJson(causeBody);
            }
            return Create(code, message, fix, candidates, cause, httpStatus);
        }

        /// <summary>Builds the subclass that matches <paramref name="code"/>.</summary>
        public static GuiroException Create(string code, string message, string? fix = null,
            IReadOnlyList<string>? candidates = null, GuiroException? cause = null, int? httpStatus = null,
            Exception? innerException = null)
        {
            return ParseCode(code) switch
            {
                GuiroErrorCode.Internal => new InternalException(message, fix, httpStatus, innerException),
                GuiroErrorCode.Usage => new UsageException(message, fix, httpStatus, innerException),
                GuiroErrorCode.NotFound => new NotFoundException(message, fix, httpStatus, innerException),
                GuiroErrorCode.Ambiguous => new AmbiguousException(message, fix, candidates, httpStatus, innerException),
                GuiroErrorCode.Unsupported => new UnsupportedException(message, fix, httpStatus, innerException),
                GuiroErrorCode.PermissionDenied => new PermissionDeniedException(message, fix, httpStatus, innerException),
                GuiroErrorCode.Timeout => new GuiroTimeoutException(message, fix, cause, httpStatus, innerException),
                GuiroErrorCode.Stale => new StaleException(message, fix, httpStatus, innerException),
                GuiroErrorCode.Disabled => new DisabledException(message, fix, httpStatus, innerException),
                GuiroErrorCode.PortInUse => new PortInUseException(message, fix, httpStatus, innerException),
                GuiroErrorCode.Forbidden => new ForbiddenException(message, fix, httpStatus, innerException),
                GuiroErrorCode.NotRunning => new GuiroNotRunningException(message, fix, innerException),
                GuiroErrorCode.ProtocolMismatch => new GuiroProtocolMismatchException(message, fix, innerException),
                GuiroErrorCode.ServerStartFailed => new ServerStartFailedException(message, fix, innerException),
                GuiroErrorCode.BinaryNotFound => new BinaryNotFoundException(message, fix, innerException),
                GuiroErrorCode.DownloadFailed => new DownloadFailedException(message, fix, innerException),
                _ => new GuiroException(code, message, fix, candidates, cause, httpStatus, innerException),
            };
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

        private static string Format(string code, string message, string? fix, IReadOnlyList<string>? candidates, GuiroException? cause)
        {
            var sb = new StringBuilder();
            sb.Append(code).Append(": ").Append(message);
            if (!string.IsNullOrEmpty(fix)) sb.Append("\nfix: ").Append(fix);
            if (candidates != null && candidates.Count > 0)
            {
                sb.Append("\ncandidates:");
                foreach (var c in candidates) sb.Append("\n  ").Append(c);
            }
            if (cause != null) sb.Append("\ncause: ").Append(cause.Message.Replace("\n", "\n  "));
            return sb.ToString();
        }
    }

    /// <summary><c>internal</c>: unexpected error in guiro.</summary>
    public class InternalException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public InternalException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("internal", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>usage</c>: bad arguments or selector syntax.</summary>
    public class UsageException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public UsageException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("usage", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>not_found</c>: the selector matched nothing.</summary>
    public class NotFoundException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public NotFoundException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("not_found", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>ambiguous</c>: the selector matched several elements; see <see cref="GuiroException.Candidates"/>.</summary>
    public class AmbiguousException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public AmbiguousException(string message, string? fix = null, IReadOnlyList<string>? candidates = null, int? httpStatus = null, Exception? innerException = null)
            : base("ambiguous", message, fix, candidates, null, httpStatus, innerException) { }
    }

    /// <summary><c>unsupported</c>: the OS or desktop does not offer the needed API.</summary>
    public class UnsupportedException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public UnsupportedException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("unsupported", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>permission_denied</c>: the OS refused; <see cref="GuiroException.Fix"/> says what to enable.</summary>
    public class PermissionDeniedException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public PermissionDeniedException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("permission_denied", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary>
    /// <c>timeout</c>: a wait or an action did not succeed in time; <see cref="GuiroException.Cause"/> is the last
    /// error before the deadline. Named with the prefix so it never clashes with <see cref="System.TimeoutException"/>
    /// in a file that imports both namespaces.
    /// </summary>
    public class GuiroTimeoutException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public GuiroTimeoutException(string message, string? fix = null, GuiroException? cause = null, int? httpStatus = null, Exception? innerException = null)
            : base("timeout", message, fix, null, cause, httpStatus, innerException) { }
    }

    /// <summary><c>stale</c>: the element no longer exists.</summary>
    public class StaleException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public StaleException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("stale", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>disabled</c>: the element is disabled; the action was not performed.</summary>
    public class DisabledException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public DisabledException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("disabled", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>port_in_use</c>: the port is taken by a program that is not guiro.</summary>
    public class PortInUseException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public PortInUseException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("port_in_use", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>forbidden</c>: no or wrong token, a browser <c>Origin</c>, or a foreign <c>Host</c>.</summary>
    public class ForbiddenException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public ForbiddenException(string message, string? fix = null, int? httpStatus = null, Exception? innerException = null)
            : base("forbidden", message, fix, null, null, httpStatus, innerException) { }
    }

    /// <summary><c>not_running</c>: no guiro answers at the address.</summary>
    public class GuiroNotRunningException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public GuiroNotRunningException(string message, string? fix = null, Exception? innerException = null)
            : base("not_running", message, fix, null, null, null, innerException) { }
    }

    /// <summary><c>protocol_mismatch</c>: the server speaks another protocol version than this SDK.</summary>
    public class GuiroProtocolMismatchException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public GuiroProtocolMismatchException(string message, string? fix = null, Exception? innerException = null)
            : base("protocol_mismatch", message, fix, null, null, null, innerException) { }
    }

    /// <summary><c>server_start_failed</c>: <c>guiro serve</c> did not start.</summary>
    public class ServerStartFailedException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public ServerStartFailedException(string message, string? fix = null, Exception? innerException = null)
            : base("server_start_failed", message, fix, null, null, null, innerException) { }
    }

    /// <summary><c>binary_not_found</c>: no guiro binary and downloading is off or impossible (contracts.md §11.6).</summary>
    public class BinaryNotFoundException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public BinaryNotFoundException(string message, string? fix = null, Exception? innerException = null)
            : base("binary_not_found", message, fix, null, null, null, innerException) { }
    }

    /// <summary><c>download_failed</c>: network, HTTP status or checksum failure while downloading guiro.</summary>
    public class DownloadFailedException : GuiroException
    {
        /// <summary>Creates the error.</summary>
        public DownloadFailedException(string message, string? fix = null, Exception? innerException = null)
            : base("download_failed", message, fix, null, null, null, innerException) { }
    }
}
