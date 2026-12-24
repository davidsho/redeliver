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

    [Given("{string} has added {string} as an {word} with a temporary password")]
    public Task GivenHasAddedAsync(string admin, string username, string role) =>
        accounts.RequireAddedUserAsync(admin, username, role);

    [When("{string} signs in with the temporary password")]
    public Task WhenSignsInWithTheTemporaryPasswordAsync(string username) =>
        accounts.SignInWithTheTemporaryPasswordAsync(username);

    [When("they change the temporary password to one of their own")]
    public Task WhenTheyChangeTheTemporaryPasswordAsync() => accounts.ChangeTheTemporaryPasswordAsync();

    [When("{string} disables {string}")]
    public Task WhenDisablesAsync(string admin, string username) => accounts.DisableAsync(admin, username);

    [When("{string} resets the password of {string}")]
    public Task WhenResetsThePasswordOfAsync(string admin, string username) =>
        accounts.ResetPasswordAsync(admin, username);

    [When("{string} makes a viewer of {string}")]
    public Task WhenMakesAViewerOfAsync(string admin, string username) => accounts.MakeViewerAsync(admin, username);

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

    [When("{int} sign-ins from one address fail, each with another username")]
    public Task WhenSignInsFromOneAddressFailAsync(int count) => accounts.FailToSignInFromOneAddressAsync(count);

    [When("{int} minutes pass")]
    public Task WhenMinutesPassAsync(int minutes) => accounts.LetMinutesPassAsync(minutes);

    [Then("{string} can sign in as an Admin")]
    public Task ThenCanSignInAsAnAdminAsync(string username) => accounts.AssertCanSignInAsAdminAsync(username);

    [Then("they can see the failures")]
    public Task ThenTheyCanSeeTheFailuresAsync() => accounts.AssertCanSeeFailuresAsync(expected: true);

    [Then("they can't see the failures")]
    public Task ThenTheyCannotSeeTheFailuresAsync() => accounts.AssertCanSeeFailuresAsync(expected: false);

    [Then("the change is refused, because there would be no Admin left")]
    public void ThenTheChangeIsRefusedBecauseThereWouldBeNoAdminLeft() => accounts.AssertRefusedToKeepAnAdmin();

    [Then("{string} can't sign in")]
    public Task ThenCannotSignInAsync(string username) => accounts.AssertCannotSignInAsync(username);

    [Then("the setup is refused, because the code is wrong")]
    public void ThenTheSetupIsRefusedBecauseTheCodeIsWrong() =>
        accounts.AssertSetupRefused(HttpStatusCode.Forbidden);

    [Then("the setup is refused, because there is an Admin already")]
    public void ThenTheSetupIsRefusedBecauseThereIsAnAdminAlready() =>
        accounts.AssertSetupRefused(HttpStatusCode.Conflict);

    [Then("a copy of their old session doesn't work")]
    public Task ThenACopyOfTheirOldSessionDoesNotWorkAsync() => accounts.AssertOldSessionDoesNotWorkAsync();

    [Then("they are signed {word}")]
    public Task ThenTheyAreSignedAsync(string inOrOut) => accounts.AssertSignedInAsync(inOrOut == "in");

    [Then("both get the same message")]
    public void ThenBothGetTheSameMessage() => accounts.AssertFailuresLookTheSame();

    [Then("signing in as {string} with the right password is {word}")]
    public Task ThenSigningInWithTheRightPasswordIsAsync(string username, string result) =>
        accounts.AssertSignInAsync(username, isAllowed: result == "allowed");

    [Then("signing in as {string} from that address is {word}")]
    public Task ThenSigningInFromThatAddressIsAsync(string username, string result) =>
        accounts.AssertSignInFromTheSameAddressAsync(username, isAllowed: result == "allowed");
}
