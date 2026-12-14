namespace PWABuilder.Common;

/// <summary>Indicates that a fetched or cached resource exceeds its byte limit.</summary>
/// <param name="maxSizeInBytes">The maximum permitted resource size.</param>
public sealed class ResourceTooLargeException(long maxSizeInBytes)
    : InvalidOperationException($"The resource exceeds the maximum allowed size of {maxSizeInBytes} bytes.");
