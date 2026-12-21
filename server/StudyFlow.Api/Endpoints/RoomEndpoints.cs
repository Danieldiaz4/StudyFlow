using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>
/// Salas de estudio (<c>/rooms</c>, etapa 5). Crear, unirse y regenerar el código usan el cubo
/// <c>RateLimiting:Rooms</c>; el latido, <c>RateLimiting:RoomPresence</c>; el resto, el social. Una sala en la que la
/// cuenta no está (o de la que la expulsaron) responde igual que una inexistente (404 <c>not_found</c>).
/// </summary>
public static class RoomEndpoints
{
    private delegate Task<RoomsResult> RoomOperation(
        IRoomsService rooms, Guid accountId, Guid roomId, CancellationToken cancellationToken);

    public static RouteGroupBuilder MapRoomEndpoints(this RouteGroupBuilder api)
    {
        var rooms = api.MapGroup("/rooms")
            .RequireAuthorization()
            .WithTags("Rooms");

        var limited = rooms.MapGroup("")
            .RequireRateLimiting(AccountRateLimitOptions.RoomsPolicy);
        limited.MapPost("", CreateAsync);
        limited.MapPost("/join", JoinAsync);
        limited.MapPost("/{id:guid}/code", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.RegenerateCodeAsync(a, r, c), ct));

        rooms.MapPost("/{id:guid}/presence", PresenceAsync)
            .RequireRateLimiting(AccountRateLimitOptions.RoomPresencePolicy);

        var social = rooms.MapGroup("")
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        social.MapGet("/current", GetCurrentAsync);
        social.MapGet("/{id:guid}", GetRoomAsync);
        social.MapPost("/{id:guid}/start", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.StartAsync(a, r, c), ct));
        social.MapPost("/{id:guid}/pause", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.PauseAsync(a, r, c), ct));
        social.MapPost("/{id:guid}/resume", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.ResumeAsync(a, r, c), ct));
        social.MapPost("/{id:guid}/end", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.EndAsync(a, r, c), ct));
        social.MapPost("/{id:guid}/leave", (Guid id, ClaimsPrincipal principal, IRoomsService service, CancellationToken ct) =>
            RunAsync(id, principal, service, static (s, a, r, c) => s.LeaveAsync(a, r, c), ct));
        social.MapDelete("/{id:guid}/participants/{accountId:guid}", RemoveParticipantAsync);

        return api;
    }

    internal static async Task<Results<Created<RoomDto>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        CreateRoomRequest request,
        ClaimsPrincipal principal,
        IRoomsService rooms,
        IOptions<RoomsOptions> options,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var plan = RoomValidator.ValidatePlan(request, options.Value, errors);
        if (!errors.IsValid || plan is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await rooms.CreateRoomAsync(accountId, plan.Value, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } created } => TypedResults.Created($"/api/v1/rooms/{created.Id}", created),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<RoomDto>, NoContent, ProblemHttpResult>> GetCurrentAsync(
        ClaimsPrincipal principal, IRoomsService rooms, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var room = await rooms.GetCurrentAsync(accountId, cancellationToken).ConfigureAwait(false);
        return room is null ? TypedResults.NoContent() : TypedResults.Ok(room);
    }

    internal static async Task<Results<Ok<RoomDto>, ValidationProblem, ProblemHttpResult>> JoinAsync(
        JoinRoomRequest request, ClaimsPrincipal principal, IRoomsService rooms, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var code = InputValidator.NormalizeInvitationCode(request.Code, errors);
        if (!errors.IsValid || code is null)
        {
            return ApiProblems.Validation(errors);
        }

        return ToResult(await rooms.JoinAsync(accountId, code, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<RoomDto>, ProblemHttpResult>> GetRoomAsync(
        Guid id, ClaimsPrincipal principal, IRoomsService rooms, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var room = await rooms.GetRoomAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return room is null ? ToProblem(RoomsFailure.NotFound) : TypedResults.Ok(room);
    }

    internal static Task<Results<Ok<RoomDto>, ValidationProblem, ProblemHttpResult>> PresenceAsync(
        Guid id, ClaimsPrincipal principal, IRoomsService rooms, CancellationToken cancellationToken) =>
        RunAsync(id, principal, rooms, static (s, a, r, c) => s.HeartbeatAsync(a, r, c), cancellationToken);

    internal static async Task<Results<Ok<RoomDto>, ValidationProblem, ProblemHttpResult>> RemoveParticipantAsync(
        Guid id, Guid accountId, ClaimsPrincipal principal, IRoomsService rooms, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return ToResult(await rooms.RemoveParticipantAsync(ownId, id, accountId, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Results<Ok<RoomDto>, ValidationProblem, ProblemHttpResult>> RunAsync(
        Guid id, ClaimsPrincipal principal, IRoomsService rooms, RoomOperation operation, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return ToResult(await operation(rooms, accountId, id, cancellationToken).ConfigureAwait(false));
    }

    private static Results<Ok<RoomDto>, ValidationProblem, ProblemHttpResult> ToResult(RoomsResult result)
    {
        if (result.Value is { } room)
        {
            return TypedResults.Ok(room);
        }

        if (result.Failure == RoomsFailure.CannotRemoveSelf)
        {
            var errors = new ValidationErrors();
            errors.Add("accountId", "No puedes expulsarte a ti mismo; sal de la sala.");
            return ApiProblems.Validation(errors);
        }

        return ToProblem(result.Failure);
    }

    internal static ProblemHttpResult ToProblem(RoomsFailure failure) => failure switch
    {
        RoomsFailure.UnknownAccount => AccountPrincipal.UnknownAccount(),
        RoomsFailure.NotFound => ApiProblems.Problem(
            StatusCodes.Status404NotFound, ErrorCodes.NotFound, "No existe o no está disponible."),
        RoomsFailure.Forbidden => ApiProblems.Problem(
            StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Solo el organizador puede hacer esto."),
        RoomsFailure.InvalidCode => ApiProblems.Problem(
            StatusCodes.Status404NotFound, ErrorCodes.InvalidCode, "El código no es válido o ha caducado."),
        RoomsFailure.NotFriends => ApiProblems.Problem(
            StatusCodes.Status403Forbidden, ErrorCodes.NotFriends, "Solo pueden unirse las amistades del organizador."),
        RoomsFailure.RoomLimit => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.RoomLimit, "Ya estás en otra sala abierta."),
        RoomsFailure.RoomFull => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.RoomFull, "La sala está llena."),
        RoomsFailure.Removed => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.Removed, "No puedes volver a esta sala."),
        RoomsFailure.AccountBlocked => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.AccountBlocked, "Has bloqueado a alguien de esta sala."),
        RoomsFailure.BlockedByAccount => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.BlockedByAccount, "No puedes unirte a esta sala."),
        RoomsFailure.InvalidState => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.InvalidState, "La sala no admite esta acción en su estado actual."),
        RoomsFailure.NotEnoughParticipants => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.NotEnoughParticipants, "Hacen falta al menos 2 personas en la sala."),
        _ => throw new InvalidOperationException($"Resultado de salas inesperado: {failure}.")
    };
}
