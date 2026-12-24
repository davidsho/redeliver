using NATS.Client.JetStream.Models;

using Redeliver.Receivers;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Loops of streams that copy from each other. NATS 2.14 and 2.15 refuse to create one, so these can't use a real
/// server.
/// </summary>
public sealed class StoredCopiesTests
{
    [Fact]
    public void Streams_that_copy_from_each_other_are_each_listed_once()
    {
        StreamConfig[] streams =
        [
            new("A", ["a.>"]) { Sources = [new StreamSource { Name = "C" }] },
            new() { Name = "B", Mirror = new StreamSource { Name = "A" } },
            new() { Name = "C", Sources = [new StreamSource { Name = "B" }, new StreamSource { Name = "C" }] }
        ];

        StoredCopies.Find(streams, "a.1").ShouldBe([new("A", "a.1"), new("B", "a.1"), new("C", "a.1")]);
    }

    [Fact]
    public void A_loop_that_makes_the_subject_longer_each_time_still_ends()
    {
        var longer = new SubjectTransform { Src = ">", Dest = "x.>" };
        StreamConfig[] streams =
        [
            new("A", ["a.>"]) { Sources = [new StreamSource { Name = "B" }] },
            new() { Name = "B", Sources = [new StreamSource { Name = "A", SubjectTransforms = [longer] }] }
        ];

        StoredCopies.Find(streams, "a.1").ShouldBe([new("A", "a.1"), new("B", "x.a.1")]);
    }
}
