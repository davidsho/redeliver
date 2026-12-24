using NATS.Client.JetStream.Models;

using Redeliver.Receivers;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Settings that a real server can't be given: NATS 2.14 and 2.15 refuse to create streams that copy from each other
/// in a loop, and renames that use a wildcard the subject doesn't have.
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

    [Theory]
    [InlineData("x.$5")]
    [InlineData("x.{{wildcard(5)}}")]
    [InlineData("x.{{wildcard(one)}}")]
    [InlineData("x.{{partition(many,1)}}")]
    [InlineData("x.{{partition(10,5)}}")]
    public void A_rename_that_makes_no_sense_is_refused_with_its_name(string to)
    {
        StreamConfig[] streams =
        [
            new("A", ["a.>"]) { SubjectTransform = new SubjectTransform { Src = "a.*", Dest = to } }
        ];

        Should.Throw<RefusedException>(() => StoredCopies.Find(streams, "a.1")).Message.ShouldContain(to[2..]);
    }
}
