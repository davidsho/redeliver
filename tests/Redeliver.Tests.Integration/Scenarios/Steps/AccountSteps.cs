using System.Net;

using Redeliver.Tests.Integration.Scenarios.Drivers;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Steps;

[Binding]
public sealed class AccountSteps(AccountDriver accounts)
{
    [Given("Redeliver has no Admin")]
    public Task GivenRedeliverHasNoAdminAsync() => accounts.RemoveAllAccountsAsync();

    [Given("Redeliver has an Admin called {string}")]
    public async Task GivenRedeliverHasAnAdminCalledAsync(string username)
    {
        await accounts.RemoveAllAccountsAsync();
        await accounts.RequireSetUpAsync(username);
    }

    [Given("{string} is signed in")]
    public Task GivenIsSignedInAsync(string username) => accounts.RequireSignInAsync(username);

    [When("someone sets up {string} with the code from the log")]
    public Task WhenSomeoneSetsUpWithTheCodeFromTheLogAsync(string username) =>
        accounts.SetUpWithTheCodeFromTheLogAsync(username);

    [When("someone sets up {string} with a wrong code")]
    public Task WhenSomeoneSetsUpWithAWrongCodeAsync(string username) => accounts.SetUpWithAWrongCodeAsync(username);

    [When("they sign out")]
    public Task WhenTheySignOutAsync() => accounts.SignOutAsync();

    [When("they come back after {int} minutes")]
    public async Task WhenTheyComeBackAfterMinutesAsync(int minutes)
    {
        await accounts.LetMinutesPassAsync(minutes);
        await accounts.UseTheSessionAsync();
    }

    [When("someone tries to sign in as {string} with a wrong password")]
    public Task WhenSomeoneTriesToSignInWithAWrongPasswordAsync(string username) => accounts.FailToSignInAsync(username);

    [When("{int} attempts to sign in as {string} fail")]
    public async Task WhenAttemptsToSignInFailAsync(int count, string username)
    {
        for (var attempt = 0; attempt < count; attempt++)
        {
            await accounts.FailToSignInAsync(username);
        }
    }

    [When("{int} minutes pass")]
    public Task WhenMinutesPassAsync(int minutes) => accounts.LetMinutesPassAsync(minutes);

    [Then("{string} can sign in as an Admin")]
    public Task ThenCanSignInAsAnAdminAsync(string username) => accounts.AssertCanSignInAsAdminAsync(username);

    [Then("{string} can't sign in")]
    public Task ThenCannotSignInAsync(string username) => accounts.AssertCannotSignInAsync(username);

    [Then("the setup is refused, because the code is wrong")]
    public void ThenTheSetupIsRefusedBecauseTheCodeIsWrong() =>
        accounts.AssertSetupRefused(HttpStatusCode.Forbidden, "isn't the current setup code");

    [Then("the setup is refused, because there is an Admin already")]
    public void ThenTheSetupIsRefusedBecauseThereIsAnAdminAlready() =>
        accounts.AssertSetupRefused(HttpStatusCode.Conflict, "already has an Admin");

    [Then("a copy of their old session doesn't work")]
    public Task ThenACopyOfTheirOldSessionDoesNotWorkAsync() => accounts.AssertOldSessionDoesNotWorkAsync();

    [Then("they are signed {word}")]
    public Task ThenTheyAreSignedAsync(string inOrOut) => accounts.AssertSignedInAsync(inOrOut == "in");

    [Then("both get the same message")]
    public void ThenBothGetTheSameMessage() => accounts.AssertFailuresLookTheSame();

    [Then("signing in as {string} with the right password is {word}")]
    public Task ThenSigningInWithTheRightPasswordIsAsync(string username, string result) =>
        accounts.AssertSignInAsync(username, isAllowed: result == "allowed");
}
