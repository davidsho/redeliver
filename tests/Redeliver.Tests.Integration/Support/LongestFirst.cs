using Redeliver.Tests.Integration.Scenarios.Features;
using Redeliver.Tests.Integration.Support;

using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestCollectionOrderer(typeof(LongestFirst))]

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Starts the classes that take longest first, so that none of them is still running alone at the end. The order
/// matters only for speed, so a class that is missing here does no harm.
/// </summary>
public sealed class LongestFirst : ITestCollectionOrderer
{
    private static readonly string[] Longest =
    [
        nameof(CallerLimitTests), nameof(MirrorFullTests), nameof(CopyRemovalTimeTests), nameof(FailureStreamTests),
        nameof(MirrorRestartTests), nameof(PostgresConnectionTests), nameof(AccountStorageTests),
        nameof(BulkReplayErrorTests), nameof(BulkReplayTests), nameof(BulkReplayResumeTests),
        nameof(MirrorHoldTests), nameof(CopyLimitTests), nameof(MirrorGapTests), nameof(UserTests),
        nameof(CopyRemovalTests), nameof(HealthTests), nameof(MetricsOutageTests), nameof(LogTests),
        nameof(PasswordChangeTests), nameof(SingleSignOnOutageTests), nameof(PasswordAccessTests),
        nameof(FailureFilterTests),
        nameof(CopyProgressTests), nameof(ReplayErrorTests), nameof(FailureRecoveryTests), nameof(LastAdminTests),
        nameof(ReceiverErrorTests), nameof(ConnectionStatusFeature), nameof(AccountsFeature),
        nameof(MirrorConsumerTests), nameof(CopyTests), nameof(FailuresFeature)
    ];

    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(
        IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : ITestCollection =>
        [.. testCollections.OrderBy(FindPlace)];

    /// <summary>A class that isn't in any other collection has one of its own, named after it.</summary>
    private static int FindPlace<TTestCollection>(TTestCollection collection)
        where TTestCollection : ITestCollection
    {
        var place = Array.FindIndex(
            Longest, name => collection.TestCollectionDisplayName.Contains($".{name} ", StringComparison.Ordinal));
        return place < 0 ? Longest.Length : place;
    }
}
