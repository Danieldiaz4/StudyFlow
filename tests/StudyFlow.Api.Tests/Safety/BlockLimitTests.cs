using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Límite de bloqueos por cuenta (<c>Friends:MaxBlocks</c> = 1).</summary>
public sealed class BlockLimitTests : SafetyTestBase
{
    public BlockLimitTests()
        : base(new ApiFactory(settings: Limits(("Friends:MaxBlocks", "1"))))
    {
    }

    [Fact]
    public async Task PutBlock_OverLimit_Returns409ButRepeatingTheExistingBlockStillWorks()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(ana, carla);
        await PutBlockAsync(ana.AccessToken, beto.AccountId);

        await AssertProblemAsync(
            await PutBlockAsync(ana.AccessToken, carla.AccountId), HttpStatusCode.Conflict, "block_limit_reached");
        Assert.Equal(HttpStatusCode.OK, (await PutBlockAsync(ana.AccessToken, beto.AccountId)).StatusCode);

        Assert.Equal(1, await CountBlocksOfAsync(ana.AccountId));
        Assert.Equal(1, await CountFriendshipsBetweenAsync(ana.AccountId, carla.AccountId));
    }
}
