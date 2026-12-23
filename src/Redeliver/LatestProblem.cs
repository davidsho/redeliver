namespace Redeliver;

/// <summary>Remembers the last problem, so that one found every few seconds is logged when it starts or changes.</summary>
internal sealed class LatestProblem
{
    private string? _description;

    /// <summary>Returns whether to log it. No problem, as null, means the next one is new even if it is the same.</summary>
    public bool IsNew(string? description)
    {
        var isNew = description is not null && description != _description;
        _description = description;
        return isNew;
    }
}
