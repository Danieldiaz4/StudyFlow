using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Endpoints de salas con el reloj falso: creación, límites, código, privacidad, cierre y tramos.</summary>
public sealed class RoomsEndpointsTests : RoomsTestBase
{
    // ---------- Crear ----------

    [Fact]
    public async Task Create_ValidPlan_Returns201LobbyWithCodeAndOrganizerInside()
    {
        var organizer = await RegisterAsync(displayName: "Ana");

        var room = await CreateAsync(organizer, 25, 5, 2);

        Assert.Equal(RoomStatuses.Lobby, room.Status);
        Assert.False(string.IsNullOrWhiteSpace(room.Code));
        Assert.True(room.IsOrganizer);
        Assert.Single(room.Participants);
        Assert.True(room.Participants[0].IsOrganizer);
        Assert.Equal(room.CreatedAtUtc.AddHours(24), room.CodeExpiresAtUtc);
    }

    [Theory]
    [InlineData(25, 5, 9)] // Bloques por encima de 8.
    [InlineData(69, 17, 3)] // 3·69 + 2·17 = 241 min: por encima de 240.
    public async Task Create_InvalidPlan_Returns400ValidationFailed(int study, int rest, int blocks)
    {
        var organizer = await RegisterAsync();

        var response = await CreateRawAsync(organizer, study, rest, blocks);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Create_SecondOpenRoom_Returns409UntilThePreviousLobbyExpires()
    {
        var organizer = await RegisterAsync();
        var first = await CreateAsync(organizer);

        await AssertProblemAsync(await CreateRawAsync(organizer), HttpStatusCode.Conflict, ErrorCodes.RoomLimit);

        // Regresión: un lobby caducado pero aún sin consolidar no bloquea una sala nueva.
        MoveClockTo(first.CreatedAtUtc.AddHours(25));
        organizer = await Renew(organizer);
        Assert.Equal(HttpStatusCode.Created, (await CreateRawAsync(organizer)).StatusCode);
    }

    // ---------- Unirse ----------

    [Fact]
    public async Task Join_OldCodeAfterRegeneration_Returns404InvalidCode()
    {
        var organizer = await RegisterAsync();
        var guest = await RegisterAsync();
        await BecomeFriendsWithAsync(organizer, guest);
        var room = await CreateAsync(organizer);
        var regenerated = await ReadSuccessAsync<RoomDto>(
            await SendAsync(HttpMethod.Post, $"{RoomsPath}/{room.Id}/code", organizer.AccessToken), HttpStatusCode.OK);

        var oldCode = await JoinRawAsync(guest, room.Code!);
        var newCode = await JoinRawAsync(guest, regenerated.Code!);

        await AssertProblemAsync(oldCode, HttpStatusCode.NotFound, ErrorCodes.InvalidCode);
        Assert.Equal(HttpStatusCode.OK, newCode.StatusCode);
    }

    [Fact]
    public async Task Join_RoomWithSixInside_Returns409RoomFull()
    {
        var organizer = await RegisterAsync();
        var room = await CreateAsync(organizer);
        for (var i = 0; i < 5; i++)
        {
            var guest = await RegisterAsync();
            await BecomeFriendsWithAsync(organizer, guest);
            await JoinAsync(guest, room.Code!);
        }

        var seventh = await RegisterAsync();
        await BecomeFriendsWithAsync(organizer, seventh);
        var response = await JoinRawAsync(seventh, room.Code!);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, ErrorCodes.RoomFull);
    }

    [Fact]
    public async Task Join_AfterBeingRemoved_Returns409RemovedAndRoomIsHidden()
    {
        var (organizer, guest, room) = await RoomWithGuestAsync();
        await RemoveRawAsync(organizer, room.Id, guest.AccountId);

        var rejoin = await JoinRawAsync(guest, room.Code!);
        var view = await GetRoomRawAsync(guest, room.Id);

        await AssertProblemAsync(rejoin, HttpStatusCode.Conflict, ErrorCodes.Removed);
        await AssertProblemAsync(view, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    // ---------- Privacidad ----------

    [Fact]
    public async Task GetRoom_NonMember_Returns404NotFound()
    {
        var (organizer, _, room) = await RoomWithGuestAsync();
        var outsider = await RegisterAsync();
        await BecomeFriendsWithAsync(organizer, outsider);

        var response = await GetRoomRawAsync(outsider, room.Id);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    // ---------- Cierre y consolidación ----------

    [Fact]
    public async Task Completion_ReportsTheExactInstantEvenWhenQueriedLater()
    {
        var (organizer, guest, room) = await RoomWithGuestAsync(studyMinutes: 5, breakMinutes: 1, blocks: 1);
        var started = await ActionAsync(organizer, room.Id, "start");
        var startInstant = started.StartedAtUtc!.Value;
        MoveClockTo(startInstant.AddMinutes(10));
        guest = await Renew(guest);

        var ended = await GetRoomAsync(guest, room.Id);
        var endedAgain = await GetRoomAsync(guest, room.Id);

        Assert.Equal(RoomStatuses.Ended, ended.Status);
        Assert.Equal(RoomEndReasons.Completed, ended.EndReason);
        Assert.Equal(startInstant.AddMinutes(5), ended.EndedAtUtc);
        Assert.Equal(ended.EndedAtUtc, endedAgain.EndedAtUtc);
    }

    [Fact]
    public async Task OrganizerLeaves_EndsTheRoomForEveryoneAndClosesTheRun()
    {
        var (organizer, guest, room) = await RunningRoomAsync();
        MoveClockTo(Now.AddMinutes(7));
        organizer = await Renew(organizer);
        guest = await Renew(guest);

        var leftRoom = await ActionAsync(organizer, room.Id, "leave");
        var guestView = await GetRoomAsync(guest, room.Id);

        Assert.Equal(RoomEndReasons.OrganizerLeft, leftRoom.EndReason);
        Assert.Equal(RoomStatuses.Ended, guestView.Status);
        Assert.Equal(RoomEndReasons.OrganizerLeft, guestView.EndReason);
        Assert.Single(guestView.Runs);
        Assert.NotNull(guestView.Runs[0].EndUtc);
        Assert.Equal(guestView.EndedAtUtc, guestView.Runs[0].EndUtc);
    }

    [Fact]
    public async Task OrganizerDeletesAccountInRunningRoom_EndsTheRoomForGuests()
    {
        var (organizer, guest, room) = await RunningRoomAsync();

        var deletion = await DeleteAccountAsync(organizer.AccessToken, Password);
        Assert.True(deletion.IsSuccessStatusCode, await deletion.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var view = await GetRoomAsync(guest, room.Id);
        Assert.Equal(RoomStatuses.Ended, view.Status);
        Assert.Equal(RoomEndReasons.OrganizerLeft, view.EndReason);
    }

    // ---------- Presencia ----------

    [Fact]
    public async Task Presence_NoBeatFor30Seconds_IsDisconnected()
    {
        var (organizer, guest, room) = await RunningRoomAsync();
        var beat = Now;
        await PresenceRawAsync(guest, room.Id);
        MoveClockTo(beat.AddSeconds(29));
        organizer = await Renew(organizer);
        guest = await Renew(guest);
        var studying = await GetRoomAsync(organizer, room.Id);

        MoveClockTo(beat.AddSeconds(30));
        var disconnected = await PresenceRawAsync(organizer, room.Id);
        var dto = await ReadSuccessAsync<RoomDto>(disconnected, HttpStatusCode.OK);

        var guestBefore = studying.Participants.Single(p => p.AccountId == guest.AccountId);
        var guestAfter = dto.Participants.Single(p => p.AccountId == guest.AccountId);
        Assert.Equal(RoomPresences.Studying, guestBefore.Presence);
        Assert.Equal(RoomPresences.Disconnected, guestAfter.Presence);
    }

    // ---------- Tramos con una orden «retrasada» (regresiones de la revisión de la etapa 5) ----------
    // Los tramos nunca se solapan ni quedan invertidos aunque la orden llegue con una hora anterior al último cambio
    // (dos dispositivos del organizador, o un reloj que retrocede). El reloj falso de la API no puede ir hacia atrás,
    // así que la orden se ejecuta con un servicio propio sobre la misma BD y un reloj fijo.

    [Fact]
    public async Task Resume_NowBeforePreviousRunEnd_NewRunStartsAtThatEndWithoutOverlap()
    {
        var (organizer, _, room) = await RunningRoomAsync();
        var pausedAt = room.Runs[0].StartUtc.AddMinutes(2);
        MoveClockTo(pausedAt);
        organizer = await Renew(organizer);
        var paused = await ActionAsync(organizer, room.Id, "pause");
        Assert.Equal(RoomStatuses.Paused, paused.Status);

        // La reanudación decidió su hora 30 s antes de que se cerrara el tramo anterior.
        var clock = new FixedTimeProvider(pausedAt.AddSeconds(-30));
        var resumed = await WithServiceAsync(clock, s =>
            s.ResumeAsync(organizer.AccountId, room.Id, TestContext.Current.CancellationToken));

        Assert.Equal(RoomsFailure.None, resumed.Failure);
        var runs = resumed.Value!.Runs;
        Assert.Equal(2, runs.Count);
        Assert.Equal(runs[0].EndUtc, runs[1].StartUtc);

        // Un minuto después del fin del primer tramo: 2 min + 1 min, sin sumar los 30 s de solape.
        clock.UtcNow = pausedAt.AddMinutes(1);
        var view = await WithServiceAsync(clock, s =>
            s.GetRoomAsync(organizer.AccountId, room.Id, TestContext.Current.CancellationToken));
        Assert.Equal(180, view!.Phase.RoomElapsedSeconds);
    }

    /// <summary>Ejecuta <paramref name="action"/> con un <see cref="RoomsService"/> sobre la BD de la API y otro reloj.</summary>
    private async Task<T> WithServiceAsync<T>(TimeProvider clock, Func<RoomsService, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        var provider = scope.ServiceProvider;
        var service = new RoomsService(
            provider.GetRequiredService<AppDbContext>(),
            provider.GetRequiredService<IOptions<RoomsOptions>>(),
            clock,
            NullLogger<RoomsService>.Instance);
        return await action(service);
    }

    /// <summary>Reloj fijo que, a diferencia de <c>FakeTimeProvider</c>, puede ponerse en el pasado.</summary>
    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(UtcNow, DateTimeKind.Utc));
    }
}
