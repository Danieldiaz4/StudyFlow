using System.Net;
using System.Text.Json;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

public sealed class FriendRequestEndpointsTests : SocialTestBase
{
    [Fact]
    public async Task RedeemThenAccept_OnlyRecipientCanAccept_AndBothBecomeFriends()
    {
        var owner = await RegisterAsync(displayName: "Beto");
        var redeemer = await RegisterAsync(displayName: "Ana");
        var code = await CreateCodeAsync(owner.AccessToken);
        var typed = $"{code[..4].ToLowerInvariant()}-  {code[4..].ToLowerInvariant()} ";

        var request = await RedeemSuccessAsync(redeemer.AccessToken, typed);

        Assert.Equal(owner.AccountId, request.AccountId);
        Assert.Equal("Beto", request.DisplayName);
        var incoming = Assert.Single((await GetRequestsAsync(owner.AccessToken)).Incoming);
        Assert.Equal(redeemer.AccountId, incoming.AccountId);
        Assert.Equal("Ana", incoming.DisplayName);
        await AssertProblemAsync(
            await AcceptAsync(redeemer.AccessToken, request.Id), HttpStatusCode.NotFound, "request_not_found");

        var accepted = await ReadSuccessAsync<FriendItemDto>(
            await AcceptAsync(owner.AccessToken, request.Id), HttpStatusCode.OK);

        Assert.Equal(redeemer.AccountId, accepted.AccountId);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, accepted.SinceUtc.UtcDateTime);
        Assert.Equal(redeemer.AccountId, Assert.Single((await GetFriendsAsync(owner.AccessToken)).Friends).AccountId);
        Assert.Equal(owner.AccountId, Assert.Single((await GetFriendsAsync(redeemer.AccessToken)).Friends).AccountId);
        Assert.Empty((await GetRequestsAsync(redeemer.AccessToken)).Outgoing);
        Assert.Empty((await GetRequestsAsync(owner.AccessToken)).Incoming);
    }

    [Fact]
    public async Task Redeem_UnknownExpiredAndRevoked_AreIndistinguishable()
    {
        var expiredOwner = await RegisterAsync();
        var revokedOwner = await RegisterAsync();
        var expiredCode = await CreateCodeAsync(expiredOwner.AccessToken);
        var revokedCode = await CreateCodeAsync(revokedOwner.AccessToken);
        await SendAsync(HttpMethod.Delete, CurrentInvitationPath, revokedOwner.AccessToken);

        Clock.Advance(TimeSpan.FromDays(7));
        var redeemer = await RegisterAsync();
        var unknownCode = InvitationCode.Generate();

        var summaries = new List<string>();
        foreach (var code in new[] { unknownCode, expiredCode, revokedCode })
        {
            var response = await RedeemAsync(redeemer.AccessToken, code);
            var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound, "invitation_invalid");
            summaries.Add(Summarize(problem));
        }

        Assert.Equal(summaries[0], summaries[1]);
        Assert.Equal(summaries[0], summaries[2]);
    }

    [Theory]
    [InlineData("own", "own_invitation")]
    [InlineData("sameTwice", "request_already_pending")]
    [InlineData("opposite", "request_already_pending")]
    public async Task Redeem_OwnOrRepeatedRequest_Returns409(string scenario, string expectedCode)
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var pending = scenario == "own" ? 0 : 1;
        if (pending == 1)
        {
            await SendRequestAsync(ana, beto);
        }

        // Un código nuevo invalida el anterior, así que se crea después de la solicitud previa.
        var (redeemer, code) = scenario switch
        {
            "own" => (ana, await CreateCodeAsync(ana.AccessToken)),
            "sameTwice" => (ana, await CreateCodeAsync(beto.AccessToken)),
            "opposite" => (beto, await CreateCodeAsync(ana.AccessToken)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        };

        await AssertProblemAsync(await RedeemAsync(redeemer.AccessToken, code), HttpStatusCode.Conflict, expectedCode);
        Assert.Equal(pending, await CountFriendRequestsBetweenAsync(ana.AccountId, beto.AccountId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectByRecipientOrCancelBySender_RemovesRequest_AndSenderCanRequestAgain(bool cancel)
    {
        var sender = await RegisterAsync();
        var recipient = await RegisterAsync();
        var requestId = await SendRequestAsync(sender, recipient);

        var response = cancel
            ? await CancelAsync(sender.AccessToken, requestId)
            : await RejectAsync(recipient.AccessToken, requestId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty((await GetRequestsAsync(recipient.AccessToken)).Incoming);
        Assert.Empty((await GetRequestsAsync(sender.AccessToken)).Outgoing);
        await SendRequestAsync(sender, recipient);
    }

    [Fact]
    public async Task SocialResponses_NeverContainAnyEmail()
    {
        var owner = await RegisterAsync();
        var redeemer = await RegisterAsync();
        var ct = TestContext.Current.CancellationToken;

        var invitationBody = await (await SendAsync(HttpMethod.Post, InvitationsPath, owner.AccessToken)).Content.ReadAsStringAsync(ct);
        var code = JsonDocument.Parse(invitationBody).RootElement.GetProperty("code").GetString()!;
        var redeemBody = await (await RedeemAsync(redeemer.AccessToken, code)).Content.ReadAsStringAsync(ct);
        var requestId = JsonDocument.Parse(redeemBody).RootElement.GetProperty("id").GetGuid();
        var acceptBody = await (await AcceptAsync(owner.AccessToken, requestId)).Content.ReadAsStringAsync(ct);
        var requestsBody = await (await SendAsync(HttpMethod.Get, FriendRequestsPath, redeemer.AccessToken)).Content.ReadAsStringAsync(ct);
        var friendsBody = await (await SendAsync(HttpMethod.Get, FriendsPath, owner.AccessToken)).Content.ReadAsStringAsync(ct);
        var currentBody = await (await SendAsync(HttpMethod.Get, CurrentInvitationPath, owner.AccessToken)).Content.ReadAsStringAsync(ct);

        foreach (var body in new[] { invitationBody, redeemBody, acceptBody, requestsBody, friendsBody, currentBody })
        {
            AssertNoEmail(body, owner.Email);
            AssertNoEmail(body, redeemer.Email);
        }
    }

    private static string Summarize(JsonElement problem) =>
        string.Join("|", Field(problem, "status"), Field(problem, "code"), Field(problem, "title"), Field(problem, "detail"));

    private static string Field(JsonElement problem, string name) =>
        problem.TryGetProperty(name, out var value) ? value.ToString() : "<ausente>";
}
