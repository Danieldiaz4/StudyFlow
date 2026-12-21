using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Los límites de salas son independientes: el latido consume <c>RoomPresencePolicy</c>, no el social.</summary>
public sealed class RoomsRateLimitTests : RoomsTestBase
{
    // Social bajo pero suficiente para la preparación (amistad y sala); si los latidos lo consumieran, la lectura fallaría.
    public RoomsRateLimitTests()
        : base(
            ("RateLimiting:RoomPresence:PermitLimit", "10"),
            ("RateLimiting:Social:PermitLimit", "12"))
    {
    }

    [Fact]
    public async Task PresenceBeats_UseTheirOwnLimitWithoutConsumingTheSocialOne()
    {
        var (organizer, guest, room) = await RoomWithGuestAsync();

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await PresenceRawAsync(guest, room.Id)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await GetRoomRawAsync(organizer, room.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PresenceRawAsync(guest, room.Id)).StatusCode);
    }
}
