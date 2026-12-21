using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Preferencia de solicitudes de amistad: <c>GET</c>/<c>PUT /me/privacy</c>.</summary>
public sealed class PrivacyTests : SafetyTestBase
{
    [Fact]
    public async Task Privacy_DefaultsToAcceptingRequests_AndPutChangesIt()
    {
        var ana = await RegisterAsync();
        var initial = await ReadSuccessAsync<PrivacyDto>(await GetPrivacyAsync(ana.AccessToken), HttpStatusCode.OK);

        var put = await ReadSuccessAsync<PrivacyDto>(
            await SetPrivacyAsync(ana.AccessToken, new { acceptsFriendRequests = false }), HttpStatusCode.OK);
        var get = await ReadSuccessAsync<PrivacyDto>(await GetPrivacyAsync(ana.AccessToken), HttpStatusCode.OK);

        Assert.True(initial.AcceptsFriendRequests);
        Assert.False(put.AcceptsFriendRequests);
        Assert.False(get.AcceptsFriendRequests);
    }
}
