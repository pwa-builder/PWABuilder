namespace PWABuilder.Models;

/// <summary>A manifest discovery failure with a safe public description and HTTP status.</summary>
/// <param name="statusCode">The HTTP status describing the failure.</param>
/// <param name="message">The safe failure details, without upstream content or internal diagnostics.</param>
/// <param name="innerException">The underlying error for server-side logging.</param>
public sealed class ManifestDetectionException(int statusCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>The HTTP error status for the public discovery endpoint.</summary>
    public int StatusCode { get; } = statusCode;
}
