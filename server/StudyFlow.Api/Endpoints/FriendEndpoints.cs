using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Infrastructure;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>
/// Solicitudes de amistad (<c>/api/v1/friend-requests</c>) y amistades (<c>/api/v1/friends</c>).
/// Un recurso ajeno responde igual que uno inexistente (404), nunca 403.
/// </summary>
public static class FriendEndpoints
{
    public static RouteGroupBuilder MapFriendEndpoints(this RouteGroupBuilder api)
    {
        var requests = api.MapGroup("/friend-requests")
            .RequireAuthorization()
            .WithTags("FriendRequests");

        // Canjear un código es lo que permitiría adivinarlos: cubo propio por cuenta y, encadenado, otro por IP
        // (crear cuentas nuevas no permite eludir el primero).
        requests.MapPost("", CreateRequestAsync)
            .RequireRateLimiting(AccountRateLimitOptions.FriendRequestsPolicy)
            .RequireIpRateLimiting(IpRateLimitOptions.FriendRequestsName);
        requests.MapGet("", GetRequestsAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        requests.MapPost("/{id:guid}/accept", AcceptRequestAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        requests.MapPost("/{id:guid}/reject", RejectRequestAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        requests.MapDelete("/{id:guid}", CancelRequestAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);

        var friends = api.MapGroup("/friends")
            .RequireAuthorization()
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy)
            .WithTags("Friends");

        friends.MapGet("", GetFriendsAsync);
        friends.MapDelete("/{accountId:guid}", RemoveFriendAsync);

        return api;
    }

    internal static async Task<Results<Created<FriendRequestItem>, ValidationProblem, ProblemHttpResult>> CreateRequestAsync(
        CreateFriendRequestRequest request, ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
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

        var result = await friends.CreateRequestAsync(accountId, code, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } item } => TypedResults.Created("/api/v1/friend-requests", item),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<FriendRequestsResponse>, ProblemHttpResult>> GetRequestsAsync(
        ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var requests = await friends.GetRequestsAsync(accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(requests);
    }

    internal static async Task<Results<Ok<FriendItem>, ProblemHttpResult>> AcceptRequestAsync(
        Guid id, ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await friends.AcceptRequestAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } friend } => TypedResults.Ok(friend),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> RejectRequestAsync(
        Guid id, ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return await friends.RejectRequestAsync(accountId, id, cancellationToken).ConfigureAwait(false)
            ? TypedResults.NoContent()
            : RequestNotFound();
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> CancelRequestAsync(
        Guid id, ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return await friends.CancelRequestAsync(accountId, id, cancellationToken).ConfigureAwait(false)
            ? TypedResults.NoContent()
            : RequestNotFound();
    }

    internal static async Task<Results<Ok<FriendsResponse>, ProblemHttpResult>> GetFriendsAsync(
        ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var list = await friends.GetFriendsAsync(accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(list);
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> RemoveFriendAsync(
        Guid accountId, ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        await friends.RemoveFriendAsync(ownId, accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult RequestNotFound() =>
        ApiProblems.Problem(StatusCodes.Status404NotFound, ErrorCodes.RequestNotFound, "La solicitud no existe.");

    internal static ProblemHttpResult ToProblem(FriendsFailure failure) => failure switch
    {
        FriendsFailure.UnknownAccount => AccountPrincipal.UnknownAccount(),
        FriendsFailure.InvitationInvalid => ApiProblems.Problem(
            StatusCodes.Status404NotFound, ErrorCodes.InvitationInvalid, "El código no es válido o ha caducado."),
        FriendsFailure.OwnInvitation => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.OwnInvitation, "Ese código es tuyo."),
        FriendsFailure.AlreadyFriends => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.AlreadyFriends, "Ya sois amigos."),
        FriendsFailure.RequestAlreadyPending => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.RequestAlreadyPending, "Ya hay una solicitud pendiente entre vosotros."),
        FriendsFailure.FriendLimitReached => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.FriendLimitReached, "Se ha alcanzado el máximo de amistades."),
        FriendsFailure.RequestLimitReached => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.RequestLimitReached, "Tienes demasiadas solicitudes pendientes."),
        FriendsFailure.RequestNotFound => RequestNotFound(),
        FriendsFailure.BlockedByAccount => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.BlockedByAccount, "No puedes enviar una solicitud a esta persona."),
        FriendsFailure.AccountBlocked => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.AccountBlocked, "Has bloqueado a esta persona. Desbloquéala en Privacidad."),
        FriendsFailure.RequestsClosed => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.RequestsClosed, "Esta persona no acepta solicitudes ahora."),
        FriendsFailure.AccountNotFound => ApiProblems.Problem(
            StatusCodes.Status404NotFound, ErrorCodes.AccountNotFound, "La cuenta no existe."),
        FriendsFailure.BlockLimitReached => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.BlockLimitReached, "Se ha alcanzado el máximo de bloqueos."),
        _ => throw new InvalidOperationException($"Resultado de amistades inesperado: {failure}.")
    };
}
