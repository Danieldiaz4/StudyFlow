using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>
/// Retos cooperativos (<c>/challenges</c>, etapa 4). Crear e invitar usan el cubo <c>RateLimiting:Challenges</c>; el
/// resto, el social. Un reto en el que la cuenta no participa ni está invitada responde igual que uno inexistente
/// (404 <c>not_found</c>).
/// </summary>
public static class ChallengeEndpoints
{
    /// <summary>
    /// Tope del cuerpo de <c>PUT /challenges/{id}/contributions/{deviceId}</c>: 500 sesiones (~115 bytes cada una)
    /// superan el tope general de 32 KB.
    /// </summary>
    public const long MaxContributionsBodyBytes = 128 * 1024;

    public static RouteGroupBuilder MapChallengeEndpoints(this RouteGroupBuilder api)
    {
        var challenges = api.MapGroup("/challenges")
            .RequireAuthorization()
            .WithTags("Challenges");

        var limited = challenges.MapGroup("")
            .RequireRateLimiting(AccountRateLimitOptions.ChallengesPolicy);
        limited.MapPost("", CreateAsync);
        limited.MapPost("/{id:guid}/invitations", InviteAsync);

        var social = challenges.MapGroup("")
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        social.MapGet("", GetChallengesAsync);
        social.MapGet("/{id:guid}", GetChallengeAsync);
        social.MapDelete("/{id:guid}/invitations/{accountId:guid}", RevokeInvitationAsync);
        social.MapPost("/{id:guid}/accept", AcceptAsync);
        social.MapPost("/{id:guid}/decline", DeclineAsync);
        social.MapPut("/{id:guid}/goal", UpdateGoalAsync);
        social.MapPost("/{id:guid}/leave", LeaveAsync);
        social.MapPut("/{id:guid}/contributions/{deviceId:guid}", SubmitContributionsAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxContributionsBodyBytes));

        return api;
    }

    internal static async Task<Results<Created<ChallengeDto>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        CreateChallengeRequest request,
        ClaimsPrincipal principal,
        IChallengesService challenges,
        IOptions<ChallengesOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var validation = ChallengeValidator.ValidateCreate(
            request, accountId, options.Value, timeProvider.GetUtcNow().UtcDateTime, errors);
        if (validation.InvalidTimeZone)
        {
            return ApiProblems.Problem(
                StatusCodes.Status400BadRequest, ErrorCodes.InvalidTimeZone, "La zona horaria no es válida.");
        }

        if (!errors.IsValid || validation.Challenge is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await challenges.CreateChallengeAsync(accountId, validation.Challenge, cancellationToken)
            .ConfigureAwait(false);
        return result switch
        {
            { Value: { } created } => TypedResults.Created($"/api/v1/challenges/{created.Id}", created),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<ChallengesResponse>, ProblemHttpResult>> GetChallengesAsync(
        ClaimsPrincipal principal, IChallengesService challenges, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return TypedResults.Ok(await challenges.GetChallengesAsync(accountId, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<ChallengeDto>, ProblemHttpResult>> GetChallengeAsync(
        Guid id, ClaimsPrincipal principal, IChallengesService challenges, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var challenge = await challenges.GetChallengeAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return challenge is null ? ToProblem(ChallengesFailure.NotFound) : TypedResults.Ok(challenge);
    }

    internal static async Task<Results<Ok<ChallengeDto>, ValidationProblem, ProblemHttpResult>> InviteAsync(
        Guid id,
        InviteToChallengeRequest request,
        ClaimsPrincipal principal,
        IChallengesService challenges,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var ids = ChallengeValidator.ValidateAccountIds(request.AccountIds, accountId, "accountIds", allowEmpty: false, errors);
        if (!errors.IsValid || ids is null)
        {
            return ApiProblems.Validation(errors);
        }

        return ToResult(await challenges.InviteAsync(accountId, id, ids, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<ChallengeDto>, ProblemHttpResult>> RevokeInvitationAsync(
        Guid id, Guid accountId, ClaimsPrincipal principal, IChallengesService challenges, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await challenges.RevokeInvitationAsync(ownId, id, accountId, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } challenge } => TypedResults.Ok(challenge),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<ChallengeDto>, ValidationProblem, ProblemHttpResult>> AcceptAsync(
        Guid id,
        ChallengeGoalRequest request,
        ClaimsPrincipal principal,
        IChallengesService challenges,
        IOptions<ChallengesOptions> options,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var goal = ChallengeValidator.ValidateGoal(request.GoalMinutes, options.Value, errors);
        if (!errors.IsValid || goal is null)
        {
            return ApiProblems.Validation(errors);
        }

        return ToResult(await challenges.AcceptAsync(accountId, id, goal.Value, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> DeclineAsync(
        Guid id, ClaimsPrincipal principal, IChallengesService challenges, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var failure = await challenges.DeclineAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return failure == ChallengesFailure.None ? TypedResults.NoContent() : ToProblem(failure);
    }

    internal static async Task<Results<Ok<ChallengeDto>, ValidationProblem, ProblemHttpResult>> UpdateGoalAsync(
        Guid id,
        ChallengeGoalRequest request,
        ClaimsPrincipal principal,
        IChallengesService challenges,
        IOptions<ChallengesOptions> options,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var goal = ChallengeValidator.ValidateGoal(request.GoalMinutes, options.Value, errors);
        if (!errors.IsValid || goal is null)
        {
            return ApiProblems.Validation(errors);
        }

        return ToResult(await challenges.UpdateGoalAsync(accountId, id, goal.Value, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<ChallengeDto>, ProblemHttpResult>> LeaveAsync(
        Guid id, ClaimsPrincipal principal, IChallengesService challenges, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await challenges.LeaveAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } challenge } => TypedResults.Ok(challenge),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<ChallengeContributionsResponse>, ValidationProblem, ProblemHttpResult>>
        SubmitContributionsAsync(
            Guid id,
            Guid deviceId,
            ChallengeContributionsRequest request,
            ClaimsPrincipal principal,
            IChallengesService challenges,
            IOptions<ChallengesOptions> options,
            TimeProvider timeProvider,
            CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        if (deviceId == Guid.Empty)
        {
            errors.Add("deviceId", "El identificador del dispositivo no es válido.");
            return ApiProblems.Validation(errors);
        }

        var sessions = ChallengeValidator.ValidateContributions(
            request, options.Value, timeProvider.GetUtcNow().UtcDateTime, errors);
        if (!errors.IsValid || sessions is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await challenges.SubmitContributionsAsync(accountId, id, deviceId, sessions, cancellationToken)
            .ConfigureAwait(false);
        return result switch
        {
            { Value: { } counted } => TypedResults.Ok(counted),
            _ => ToProblem(result.Failure)
        };
    }

    private static Results<Ok<ChallengeDto>, ValidationProblem, ProblemHttpResult> ToResult(
        ChallengesResult<ChallengeDto> result) => result switch
        {
            { Value: { } challenge } => TypedResults.Ok(challenge),
            _ => ToProblem(result.Failure)
        };

    internal static ProblemHttpResult ToProblem(ChallengesFailure failure) => failure switch
    {
        ChallengesFailure.UnknownAccount => AccountPrincipal.UnknownAccount(),
        ChallengesFailure.NotFound => ApiProblems.Problem(
            StatusCodes.Status404NotFound, ErrorCodes.NotFound, "No existe o no está disponible."),
        ChallengesFailure.Forbidden => ApiProblems.Problem(
            StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "No puedes hacer esto en este reto."),
        ChallengesFailure.NotFriends => ApiProblems.Problem(
            StatusCodes.Status400BadRequest, ErrorCodes.NotFriends, "Solo puedes invitar a tus amistades."),
        ChallengesFailure.ChallengeLimit => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.ChallengeLimit, "Has alcanzado el máximo de retos en curso."),
        ChallengesFailure.ParticipantLimit => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.ParticipantLimit, "El reto ha alcanzado el máximo de participantes."),
        ChallengesFailure.ChallengeStarted => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.ChallengeStarted, "El reto ya ha empezado."),
        ChallengesFailure.ChallengeEnded => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.ChallengeEnded, "El reto ya ha terminado."),
        ChallengesFailure.ChallengeNotStarted => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.ChallengeNotStarted, "El reto aún no ha empezado."),
        ChallengesFailure.SubmissionClosed => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.SubmissionClosed, "El reto ya no admite envíos."),
        ChallengesFailure.AccountBlocked => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.AccountBlocked, "Has bloqueado al organizador del reto."),
        ChallengesFailure.BlockedByAccount => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.BlockedByAccount, "No puedes unirte a este reto."),
        _ => throw new InvalidOperationException($"Resultado de retos inesperado: {failure}.")
    };
}
