using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de retos cooperativos (etapa 4). Amplía <see cref="SafetyTestBase"/> (amistades, bloqueos,
/// eliminación de cuenta) con límites de retos altos y llamadas de alto nivel a <c>/challenges</c>.
/// El reloj falso se adelanta con <see cref="MoveClockTo"/>; después hay que renovar los tokens con
/// <see cref="Renew"/>, porque los JWT caducan a los 15 minutos.
/// </summary>
public abstract class ChallengesTestBase : SafetyTestBase
{
    protected const string ChallengesPath = "/api/v1/challenges";
    protected const string Zone = "Europe/Madrid";

    protected ChallengesTestBase()
        : base(new ApiFactory(settings: ChallengeSettings()))
    {
    }

    protected ChallengesTestBase(ApiFactory factory)
        : base(factory)
    {
    }

    /// <summary>Límites de peticiones altos para los tests de retos.</summary>
    protected static Dictionary<string, string?> ChallengeSettings() => Limits(
        ("RateLimiting:Challenges:PermitLimit", "10000"),
        ("RateLimiting:Reports:PermitLimit", "10000"),
        ("RateLimiting:AccountDeletion:PermitLimit", "10000"));

    /// <summary>Ahora según el reloj falso, en UTC.</summary>
    protected DateTime Now => Clock.GetUtcNow().UtcDateTime;

    protected static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Inicio por defecto: dos días después del día UTC actual; queda entre mañana y +30 días en Madrid.</summary>
    protected DateOnly DefaultStartDate => DateOnly.FromDateTime(Now).AddDays(2);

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
        AuthResponseDto organizer, IEnumerable<AuthResponseDto> invitees, string? timeZoneId = Zone,
        DateOnly? startDate = null, int goalMinutes = 60, string title = "Examen de cálculo") =>
        SendAsync(HttpMethod.Post, ChallengesPath, organizer.AccessToken, new
        {
            title,
            startDate = Iso(startDate ?? DefaultStartDate),
            timeZoneId,
            goalMinutes,
            inviteeIds = invitees.Select(i => i.AccountId).ToArray()
        });

    /// <summary>Crea un reto (201) y devuelve su detalle.</summary>
    protected async Task<ChallengeDto> CreateAsync(AuthResponseDto organizer, params AuthResponseDto[] invitees) =>
        await ReadSuccessAsync<ChallengeDto>(await CreateRawAsync(organizer, invitees), HttpStatusCode.Created);

    protected Task<HttpResponseMessage> GetRawAsync(AuthResponseDto account, Guid challengeId) =>
        SendAsync(HttpMethod.Get, $"{ChallengesPath}/{challengeId}", account.AccessToken);

    protected async Task<ChallengeDto> GetAsync(AuthResponseDto account, Guid challengeId) =>
        await ReadSuccessAsync<ChallengeDto>(await GetRawAsync(account, challengeId), HttpStatusCode.OK);

    protected async Task<ChallengesDto> ListAsync(AuthResponseDto account) =>
        await ReadSuccessAsync<ChallengesDto>(
            await SendAsync(HttpMethod.Get, ChallengesPath, account.AccessToken), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> InviteRawAsync(
        AuthResponseDto organizer, Guid challengeId, params AuthResponseDto[] invitees) =>
        SendAsync(HttpMethod.Post, $"{ChallengesPath}/{challengeId}/invitations", organizer.AccessToken,
            new { accountIds = invitees.Select(i => i.AccountId).ToArray() });

    protected Task<HttpResponseMessage> AcceptRawAsync(AuthResponseDto account, Guid challengeId, int goalMinutes) =>
        SendAsync(HttpMethod.Post, $"{ChallengesPath}/{challengeId}/accept", account.AccessToken, new { goalMinutes });

    /// <summary>Acepta la invitación (200) y devuelve el reto.</summary>
    protected async Task<ChallengeDto> AcceptAsync(AuthResponseDto account, Guid challengeId, int goalMinutes) =>
        await ReadSuccessAsync<ChallengeDto>(await AcceptRawAsync(account, challengeId, goalMinutes), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> DeclineRawAsync(AuthResponseDto account, Guid challengeId) =>
        SendAsync(HttpMethod.Post, $"{ChallengesPath}/{challengeId}/decline", account.AccessToken);

    protected Task<HttpResponseMessage> LeaveRawAsync(AuthResponseDto account, Guid challengeId) =>
        SendAsync(HttpMethod.Post, $"{ChallengesPath}/{challengeId}/leave", account.AccessToken);

    /// <summary>Abandona el reto (200) y devuelve el reto.</summary>
    protected async Task<ChallengeDto> LeaveAsync(AuthResponseDto account, Guid challengeId) =>
        await ReadSuccessAsync<ChallengeDto>(await LeaveRawAsync(account, challengeId), HttpStatusCode.OK);

    /// <summary>Envía el conjunto de sesiones de un dispositivo.</summary>
    protected Task<HttpResponseMessage> SubmitRawAsync(
        AuthResponseDto account, Guid challengeId, Guid deviceId,
        params (Guid SessionId, DateTime StartedAtUtc, int DurationSeconds)[] sessions) =>
        SendAsync(HttpMethod.Put, $"{ChallengesPath}/{challengeId}/contributions/{deviceId}", account.AccessToken, new
        {
            sessions = sessions.Select(s => new { sessionId = s.SessionId, startedAtUtc = s.StartedAtUtc, durationSeconds = s.DurationSeconds })
        });

    /// <summary>Envía el conjunto de sesiones (200) y devuelve los segundos contados del participante.</summary>
    protected async Task<int> SubmitAsync(
        AuthResponseDto account, Guid challengeId, Guid deviceId,
        params (Guid SessionId, DateTime StartedAtUtc, int DurationSeconds)[] sessions) =>
        (await ReadSuccessAsync<ChallengeContributionsDto>(
            await SubmitRawAsync(account, challengeId, deviceId, sessions), HttpStatusCode.OK)).CountedSeconds;

    /// <summary>Sesión que empieza en <paramref name="startedAtUtc"/> y dura <paramref name="minutes"/> minutos.</summary>
    protected static (Guid SessionId, DateTime StartedAtUtc, int DurationSeconds) Session(DateTime startedAtUtc, int minutes) =>
        (Guid.NewGuid(), startedAtUtc, minutes * 60);

    // ---------- Lectura de la BD ----------

    /// <summary>Filas de participante de un reto, tal como están en la BD.</summary>
    protected Task<List<ChallengeParticipant>> ParticipantRowsAsync(Guid challengeId) =>
        QueryDbAsync(db => db.ChallengeParticipants.AsNoTracking().Where(p => p.ChallengeId == challengeId).ToListAsync());

    /// <summary>Contribuciones guardadas de una sesión concreta, en cualquier dispositivo.</summary>
    protected Task<int> CountContributionsOfSessionAsync(Guid challengeId, Guid sessionId) =>
        QueryDbAsync(db => db.ChallengeContributions.CountAsync(c => c.ChallengeId == challengeId && c.SessionId == sessionId));

    // ---------- Escenarios ----------

    /// <summary>Organizador y un invitado que acepta con <paramref name="goalMinutes"/>: dos participantes activos.</summary>
    protected async Task<ChallengeDto> PairChallengeAsync(
        AuthResponseDto organizer, AuthResponseDto guest, int goalMinutes = 60)
    {
        await BecomeFriendsWithAsync(organizer, guest);
        var created = await ReadSuccessAsync<ChallengeDto>(
            await CreateRawAsync(organizer, [guest], goalMinutes: goalMinutes), HttpStatusCode.Created);
        return await AcceptAsync(guest, created.Id, goalMinutes);
    }
}
