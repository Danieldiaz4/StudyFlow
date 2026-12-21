using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

public sealed class RegisterAtomicityTests : ApiTestBase
{
    [Fact]
    public async Task Register_SixConcurrentRequestsSameEmail_OneCreatedAndFiveConflicts()
    {
        var email = NewEmail();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => PostAsync(RegisterPath, new { email, password = Password, displayName = "Ana" })));

        var created = responses.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        Assert.Single(created);
        foreach (var conflict in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "email_taken");
        }

        var accountId = (await ReadSuccessAsync<AuthResponseDto>(created[0], HttpStatusCode.Created)).AccountId;
        Assert.Equal(1, await CountAccountsWithEmailAsync(email));
        Assert.Single(await SessionsOfAsync(accountId));
    }

    [Fact]
    public async Task Register_SessionTokenFailure_CreatesNoAccount_AndRetrySucceeds()
    {
        var email = NewEmail();
        Factory.TokenFaults.FailRefreshTokenGeneration = true;

        var failed = await PostAsync(RegisterPath, new { email, password = Password, displayName = "Ana" });

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(0, await CountAccountsWithEmailAsync(email));

        Factory.TokenFaults.FailRefreshTokenGeneration = false;
        var retry = await PostAsync(RegisterPath, new { email, password = Password, displayName = "Ana" });

        var account = await ReadSuccessAsync<AuthResponseDto>(retry, HttpStatusCode.Created);
        Assert.Equal(1, await CountAccountsWithEmailAsync(email));
        Assert.Single(await SessionsOfAsync(account.AccountId));
    }
}
