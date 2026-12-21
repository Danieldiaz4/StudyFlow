using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de salas de estudio (etapa 5). Amplía <see cref="SafetyTestBase"/> con límites de salas altos y
/// llamadas de alto nivel a <c>/rooms</c>. Igual que en retos, tras adelantar el reloj hay que renovar los tokens con
/// <see cref="Renew"/> (los JWT caducan a los 15 minutos).
/// </summary>
public abstract class RoomsTestBase : SafetyTestBase
{
    protected const string RoomsPath = "/api/v1/rooms";

    private static readonly (string Key, string Value)[] HighRoomLimits =
    [
        ("RateLimiting:Rooms:PermitLimit", "10000"),
        ("RateLimiting:RoomPresence:PermitLimit", "10000"),
        ("RateLimiting:Reports:PermitLimit", "10000"),
        ("RateLimiting:AccountDeletion:PermitLimit", "10000")
    ];

    protected RoomsTestBase()
        : this([])
    {
    }

    /// <summary>Límites de salas altos salvo los indicados (que tienen prioridad).</summary>
    protected RoomsTestBase(params (string Key, string Value)[] overrides)
        : base(new ApiFactory(settings: Limits([.. HighRoomLimits, .. overrides])))
    {
    }

    /// <summary>Ahora según el reloj falso, en UTC.</summary>
    protected DateTime Now => Clock.GetUtcNow().UtcDateTime;

    /// <summary>Adelanta el reloj falso hasta <paramref name="utc"/>.</summary>
    protected void MoveClockTo(DateTime utc) => Clock.Advance(utc - Now);

    /// <summary>Renueva el token tras adelantar el reloj. El refresco rota el token: usar siempre el devuelto.</summary>
    protected Task<AuthResponseDto> Renew(AuthResponseDto account) => RefreshSuccessAsync(account.RefreshToken);

    /// <summary>Hace amigos a <paramref name="organizer"/> con cada invitado.</summary>
    protected async Task BecomeFriendsWithAsync(AuthResponseDto organizer, params AuthResponseDto[] invitees)
    {
        foreach (var invitee in invitees)
        {
            await BecomeFriendsAsync(invitee, organizer);
        }
    }

    // ---------- Llamadas ----------

    protected Task<HttpResponseMessage> CreateRawAsync(
        AuthResponseDto organizer, int studyMinutes = 25, int breakMinutes = 5, int blocks = 2) =>
        SendAsync(HttpMethod.Post, RoomsPath, organizer.AccessToken, new
        {
            studyMinutes,
            breakMinutes,
            blocks
        });

    /// <summary>Crea una sala (201) y devuelve su DTO con el código en claro.</summary>
    protected async Task<RoomDto> CreateAsync(
        AuthResponseDto organizer, int studyMinutes = 25, int breakMinutes = 5, int blocks = 2) =>
        await ReadSuccessAsync<RoomDto>(
            await CreateRawAsync(organizer, studyMinutes, breakMinutes, blocks), HttpStatusCode.Created);

    protected Task<HttpResponseMessage> JoinRawAsync(AuthResponseDto account, string? code) =>
        SendAsync(HttpMethod.Post, $"{RoomsPath}/join", account.AccessToken, new { code });

    protected async Task<RoomDto> JoinAsync(AuthResponseDto account, string code) =>
        await ReadSuccessAsync<RoomDto>(await JoinRawAsync(account, code), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> GetRoomRawAsync(AuthResponseDto account, Guid roomId) =>
        SendAsync(HttpMethod.Get, $"{RoomsPath}/{roomId}", account.AccessToken);

    protected async Task<RoomDto> GetRoomAsync(AuthResponseDto account, Guid roomId) =>
        await ReadSuccessAsync<RoomDto>(await GetRoomRawAsync(account, roomId), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> ActionRawAsync(AuthResponseDto account, Guid roomId, string action) =>
        SendAsync(HttpMethod.Post, $"{RoomsPath}/{roomId}/{action}", account.AccessToken);

    /// <summary>Acción sobre la sala (200) que devuelve el DTO resultante.</summary>
    protected async Task<RoomDto> ActionAsync(AuthResponseDto account, Guid roomId, string action) =>
        await ReadSuccessAsync<RoomDto>(await ActionRawAsync(account, roomId, action), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> PresenceRawAsync(AuthResponseDto account, Guid roomId) =>
        ActionRawAsync(account, roomId, "presence");

    protected Task<HttpResponseMessage> RemoveRawAsync(AuthResponseDto organizer, Guid roomId, Guid targetId) =>
        SendAsync(HttpMethod.Delete, $"{RoomsPath}/{roomId}/participants/{targetId}", organizer.AccessToken);

    protected Task<HttpResponseMessage> CurrentRawAsync(AuthResponseDto account) =>
        SendAsync(HttpMethod.Get, $"{RoomsPath}/current", account.AccessToken);

    // ---------- Escenarios ----------

    /// <summary>Organizador y un invitado amigo que se une a una sala en <c>lobby</c>.</summary>
    protected async Task<(AuthResponseDto Organizer, AuthResponseDto Guest, RoomDto Room)> RoomWithGuestAsync(
        int studyMinutes = 25, int breakMinutes = 5, int blocks = 2)
    {
        var organizer = await RegisterAsync(displayName: "Organizadora");
        var guest = await RegisterAsync(displayName: "Invitado");
        await BecomeFriendsWithAsync(organizer, guest);
        var room = await CreateAsync(organizer, studyMinutes, breakMinutes, blocks);
        await JoinAsync(guest, room.Code!);
        return (organizer, guest, room);
    }

    /// <summary>Sala de un organizador y un invitado ya dentro, iniciada.</summary>
    protected async Task<(AuthResponseDto Organizer, AuthResponseDto Guest, RoomDto Room)> RunningRoomAsync(
        int studyMinutes = 25, int breakMinutes = 5, int blocks = 2)
    {
        var (organizer, guest, room) = await RoomWithGuestAsync(studyMinutes, breakMinutes, blocks);
        var started = await ActionAsync(organizer, room.Id, "start");
        return (organizer, guest, started);
    }

    // ---------- Lectura de la BD ----------

    protected Task<int> CountRoomsOfOrganizerAsync(Guid organizerId) =>
        QueryDbAsync(db => db.StudyRooms.CountAsync(r => r.OrganizerId == organizerId));
}
