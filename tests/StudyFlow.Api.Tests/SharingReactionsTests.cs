using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Reacciones (<c>PUT/DELETE /posts/{id}/reaction</c>) y sus efectos al eliminar una amistad, bloquear o borrar la
/// cuenta: solo se borran las reacciones cruzadas entre las dos personas afectadas.
/// </summary>
public sealed class SharingReactionsTests : SharingTestBase
{
    [Fact]
    public async Task Reaction_PutRepeatReplaceAndDelete_KeepsAtMostOnePerAccount()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        var post = await PublishAchievementAsync(ana, "first-session");

        await AssertProblemAsync(
            await PutReactionAsync(ana.AccessToken, post.Id, "applause"), HttpStatusCode.BadRequest, "own_post");
        Assert.Equal(new ReactionSummaryDto(1, 0, 0, 0, "applause"), await ReactAsync(beto, post.Id, "applause"));
        Assert.Equal(new ReactionSummaryDto(1, 0, 0, 0, "applause"), await ReactAsync(beto, post.Id, "applause"));
        Assert.Equal(new ReactionSummaryDto(0, 0, 1, 0, "fire"), await ReactAsync(beto, post.Id, "fire"));
        Assert.Equal(1, await CountReactionsOnAsync(post.Id));

        await ReadSuccessAsync<ReactionSummaryDto>(await RemoveReactionAsync(beto.AccessToken, post.Id), HttpStatusCode.OK);
        var second = await ReadSuccessAsync<ReactionSummaryDto>(
            await RemoveReactionAsync(beto.AccessToken, post.Id), HttpStatusCode.OK);

        Assert.Equal(new ReactionSummaryDto(0, 0, 0, 0, null), second);
        Assert.Equal(0, await CountReactionsOnAsync(post.Id));
    }

    [Fact]
    public async Task Reaction_NotAFriendOrBlockedInEitherDirection_Returns404NotFound()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        var stranger = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(ana, carla);
        var fromAna = await PublishAchievementAsync(ana, "first-session");
        var fromBeto = await PublishAchievementAsync(beto, "sessions-10");
        await SeedBlockAsync(ana.AccountId, beto.AccountId);
        await SeedBlockAsync(carla.AccountId, ana.AccountId);

        await AssertProblemAsync(
            await PutReactionAsync(stranger.AccessToken, fromAna.Id, "applause"), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(
            await RemoveReactionAsync(stranger.AccessToken, fromAna.Id), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(
            await PutReactionAsync(beto.AccessToken, fromAna.Id, "applause"), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(
            await PutReactionAsync(ana.AccessToken, fromBeto.Id, "applause"), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(
            await PutReactionAsync(carla.AccessToken, fromAna.Id, "applause"), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(0, await CountReactionsOnAsync(fromAna.Id));
    }

    [Fact]
    public async Task PutReaction_ResponseDoesNotRevealWhoReacted()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(ana, carla);
        var post = await PublishAchievementAsync(ana, "first-session");
        await ReactAsync(carla, post.Id, "fire");

        var response = await PutReactionAsync(beto.AccessToken, post.Id, "applause");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(carla.AccountId.ToString(), body);
        Assert.DoesNotContain(beto.AccountId.ToString(), body);
        AssertNoPrivateData(body, beto);
    }

    // ---------- Efectos de eliminar amistad, bloquear y borrar cuenta ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveFriendOrBlock_DeletesReactionsBetweenThemOnly(bool block)
    {
        var (ana, beto, carla, fromAna, fromBeto) = await SetUpTriangleAsync();

        var response = block
            ? await PutBlockAsync(ana.AccessToken, beto.AccountId)
            : await RemoveFriendAsync(ana.AccessToken, beto.AccountId);

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await CountReactionsByOnAsync(beto.AccountId, fromAna.Id));
        Assert.Equal(0, await CountReactionsByOnAsync(ana.AccountId, fromBeto.Id));
        Assert.Equal(1, await CountReactionsByOnAsync(carla.AccountId, fromAna.Id));
        Assert.Equal(1, await CountReactionsByOnAsync(carla.AccountId, fromBeto.Id));
    }

    [Fact]
    public async Task DeleteAccount_RemovesItsPostsShowcaseAndReactionsOnOthersPosts()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        var anaPost = await PublishAchievementAsync(ana, "first-session");
        var betoPost = await PublishAchievementAsync(beto, "sessions-10");
        await ReactAsync(beto, anaPost.Id, "applause");
        await ReactAsync(ana, betoPost.Id, "fire");
        await ReadSuccessAsync<ShowcaseDto>(
            await SetShowcaseAsync(ana.AccessToken, new { achievementIds = new[] { "first-session" } }), HttpStatusCode.OK);

        var response = await DeleteAccountAsync(ana.AccessToken, Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await PostExistsAsync(anaPost.Id));
        Assert.Equal(0, await CountPostsOfAsync(ana.AccountId));
        Assert.Empty(await ShowcaseOfAsync(ana.AccountId));
        Assert.Equal(0, await CountReactionsOnAsync(anaPost.Id));
        Assert.Equal(0, await CountReactionsOnAsync(betoPost.Id));
        Assert.True(await PostExistsAsync(betoPost.Id));
        Assert.Equal(1, await CountPostsOfAsync(beto.AccountId));
    }

    /// <summary>
    /// Ana, Beto y Carla son amigos entre sí. Ana y Beto reaccionan a la publicación del otro, y Carla reacciona a
    /// las dos (esas reacciones de terceros deben conservarse).
    /// </summary>
    private async Task<(AuthResponseDto Ana, AuthResponseDto Beto, AuthResponseDto Carla, PostDto FromAna, PostDto FromBeto)>
        SetUpTriangleAsync()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(ana, carla);
        await BecomeFriendsAsync(beto, carla);
        var fromAna = await PublishAchievementAsync(ana, "first-session");
        var fromBeto = await PublishAchievementAsync(beto, "sessions-10");
        await ReactAsync(beto, fromAna.Id, "applause");
        await ReactAsync(ana, fromBeto.Id, "cheer");
        await ReactAsync(carla, fromAna.Id, "fire");
        await ReactAsync(carla, fromBeto.Id, "party");

        return (ana, beto, carla, fromAna, fromBeto);
    }
}
