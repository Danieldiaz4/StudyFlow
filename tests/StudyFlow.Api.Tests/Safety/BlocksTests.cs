using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Bloquear y desbloquear: requisito de relación, idempotencia y aislamiento.</summary>
public sealed class BlocksTests : SafetyTestBase
{
    [Theory]
    [InlineData("friend")]
    [InlineData("incoming")]
    [InlineData("outgoing")]
    public async Task PutBlock_WithRelation_DeletesFriendshipAndRequestsAndIsIdempotent(string relation)
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync(displayName: "Beto");
        switch (relation)
        {
            case "friend":
                await BecomeFriendsAsync(ana, beto);
                break;
            case "incoming":
                await SendRequestAsync(beto, ana);
                break;
            case "outgoing":
                await SendRequestAsync(ana, beto);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(relation), relation, null);
        }

        var blocked = await ReadSuccessAsync<BlockedItemDto>(
            await PutBlockAsync(ana.AccessToken, beto.AccountId), HttpStatusCode.OK);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var again = await ReadSuccessAsync<BlockedItemDto>(
            await PutBlockAsync(ana.AccessToken, beto.AccountId), HttpStatusCode.OK);

        Assert.Equal(beto.AccountId, blocked.AccountId);
        Assert.Equal("Beto", blocked.DisplayName);
        Assert.Equal(blocked.BlockedAtUtc, again.BlockedAtUtc);
        Assert.Equal(1, await CountBlocksDirectedAsync(ana.AccountId, beto.AccountId));
        Assert.Equal(0, await CountFriendshipsBetweenAsync(ana.AccountId, beto.AccountId));
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(ana.AccountId, beto.AccountId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PutBlock_WithoutRelation_Returns404AndStoresNothing(bool ownAccount)
    {
        var ana = await RegisterAsync();
        var stranger = await RegisterAsync();
        var targetId = ownAccount ? ana.AccountId : stranger.AccountId;

        await AssertProblemAsync(
            await PutBlockAsync(ana.AccessToken, targetId), HttpStatusCode.NotFound, "account_not_found");
        Assert.Equal(0, await CountBlocksOfAsync(ana.AccountId));
    }

    [Fact]
    public async Task Unblock_OrphanRequestLeftByRace_DeletesItSoItDoesNotReappear()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        // Simula la carrera bajo RCSI: un bloqueo y una solicitud de la pareja confirmados a la vez.
        await SeedBlockAsync(ana.AccountId, beto.AccountId);
        await SeedRequestAsync(beto.AccountId, ana.AccountId);

        var response = await UnblockAsync(ana.AccessToken, beto.AccountId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(ana.AccountId, beto.AccountId));
        Assert.Empty((await GetRequestsAsync(ana.AccessToken)).Incoming);
    }

    [Fact]
    public async Task Blocks_OthersCannotSeeOrUndoThem_AndUnblockDoesNotRestoreFriendship()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await PutBlockAsync(ana.AccessToken, beto.AccountId);

        Assert.Single((await GetBlocksAsync(ana.AccessToken)).Blocked);
        Assert.Empty((await GetBlocksAsync(carla.AccessToken)).Blocked);
        Assert.Empty((await GetBlocksAsync(beto.AccessToken)).Blocked);
        await UnblockAsync(carla.AccessToken, beto.AccountId);
        Assert.Equal(1, await CountBlocksDirectedAsync(ana.AccountId, beto.AccountId));

        var response = await UnblockAsync(ana.AccessToken, beto.AccountId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountBlocksDirectedAsync(ana.AccountId, beto.AccountId));
        Assert.Empty((await GetFriendsAsync(ana.AccessToken)).Friends);
    }
}
