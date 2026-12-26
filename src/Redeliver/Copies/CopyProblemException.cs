namespace Redeliver.Copies;

/// <summary>A stream can't be copied as it is. The message says why, for the page.</summary>
public sealed class CopyProblemException(string message) : Exception(message);
