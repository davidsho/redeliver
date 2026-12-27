using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>ALLOWED_SUBJECTS isn't set, as in a new installation.</summary>
public sealed class NoAllowedSubjectsTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>
{
    [Fact]
    public async Task No_edited_copy_or_new_message_can_be_sent_but_replays_can()
    {
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        var id = await fixture.AddFailureAsync("ORDERS", "ORDERS.a");
        using var browser = new Browser(fixture.App);
        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        var form = new EditForm(browser);

        (await form.StartAsync(EditForm.OfFailure(id))).AllowedSubjects.ShouldBeEmpty();
        var answer = await form.SendFromFailureAsync(id, new { subject = "ORDERS.a", headers = Array.Empty<object>() });

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.Detail.ShouldNotBeNull().ShouldContain("An administrator must first set ALLOWED_SUBJECTS");
        (await form.StartAsync(EditForm.OfNewMessage)).AllowedSubjects.ShouldBeEmpty();
        (await form.SendNewAsync(new { subject = "ORDERS.a", headers = Array.Empty<object>() })).Status
            .ShouldBe(HttpStatusCode.Forbidden);
        (await services.ReadAllAsync("ORDERS")).ShouldBeEmpty();
        (await new FailureList(browser).ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);
    }
}
