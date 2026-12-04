namespace AiNetDecompiler.Diagnostics;

/// <summary>Single definition of which exceptions callers treat as an expected failure of one input or one assembly.</summary>
internal static class FailurePolicy
{
    /// <summary>Invalid arguments, unreadable or malformed files, failed validation: reported, never a crash.</summary>
    internal static bool IsExpected(Exception exception) =>
        exception is ArgumentException or IOException or UnauthorizedAccessException or BadImageFormatException
            or InvalidOperationException or InvalidDataException or NotSupportedException;

    /// <summary>
    /// Any failure confined to one assembly, including unexpected decompiler errors. Cancellation and process-fatal
    /// errors are excluded so they propagate.
    /// </summary>
    internal static bool IsRecoverable(Exception exception) =>
        exception is not (OperationCanceledException or OutOfMemoryException or StackOverflowException
            or AccessViolationException or AppDomainUnloadedException or ThreadAbortException)
        && (exception is AggregateException aggregate
            ? aggregate.InnerExceptions.All(IsRecoverable)
            : exception.InnerException is null || IsRecoverable(exception.InnerException));
}
