using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Preferencias de compartir automáticamente en <c>GET</c>/<c>PUT /me/privacy</c> (etapa 3).</summary>
public sealed class SharingPrivacyTests : SharingTestBase
{
    [Fact]
    public async Task PutPrivacy_AutoShareIsOffByDefault_AndOmittedFieldsKeepTheirValues()
    {
        var ana = await RegisterAsync();
        var initial = await GetPrivacyDtoAsync(ana.AccessToken);

        await SetPrivacyAsync(ana.AccessToken, new { acceptsFriendRequests = true, autoShareAchievements = true });
        var put = await ReadSuccessAsync<PrivacyDto>(
            await SetPrivacyAsync(ana.AccessToken, new { acceptsFriendRequests = false, autoShareWeeklyGoals = true }),
            HttpStatusCode.OK);
        var get = await GetPrivacyDtoAsync(ana.AccessToken);

        Assert.True(initial.AcceptsFriendRequests);
        Assert.False(initial.AutoShareAchievements);
        Assert.False(initial.AutoShareWeeklyGoals);
        Assert.False(put.AcceptsFriendRequests);
        Assert.True(put.AutoShareAchievements);
        Assert.True(put.AutoShareWeeklyGoals);
        Assert.Equal(put, get);
    }
}
