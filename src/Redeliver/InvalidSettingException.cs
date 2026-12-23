namespace Redeliver;

/// <summary>A setting is missing or wrong. The message names it and says how to fix it.</summary>
public sealed class InvalidSettingException(string message) : Exception(message);
