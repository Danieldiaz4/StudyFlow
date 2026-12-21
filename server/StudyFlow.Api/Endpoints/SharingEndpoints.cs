using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>
/// Publicaciones propias (<c>/me/posts</c>, <c>/me/showcase</c>), perfil de una amistad
/// (<c>/friends/{accountId}/profile</c>), actividad (<c>/feed</c>) y reacciones (<c>/posts/{id}/reaction</c>).
/// Todas usan el cubo social. Un recurso ajeno o no visible responde igual que uno inexistente (404 <c>not_found</c>).
/// </summary>
public static class SharingEndpoints
{
    public static RouteGroupBuilder MapSharingEndpoints(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me")
            .RequireAuthorization()
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy)
            .WithTags("Sharing");

        me.MapPost("/posts", CreatePostAsync);
        me.MapGet("/posts", GetMyPostsAsync);
        me.MapDelete("/posts/{id:guid}", DeletePostAsync);
        me.MapPut("/showcase", SetShowcaseAsync);

        var social = api.MapGroup("")
            .RequireAuthorization()
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy)
            .WithTags("Sharing");

        social.MapGet("/friends/{accountId:guid}/profile", GetFriendProfileAsync);
        social.MapGet("/feed", GetFeedAsync);
        social.MapPut("/posts/{id:guid}/reaction", SetReactionAsync);
        social.MapDelete("/posts/{id:guid}/reaction", RemoveReactionAsync);

        return api;
    }

    internal static async Task<Results<Created<PostDto>, Ok<PostDto>, ValidationProblem, ProblemHttpResult>> CreatePostAsync(
        CreatePostRequest request,
        ClaimsPrincipal principal,
        ISharingService sharing,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var post = SharingValidator.ValidateNewPost(request, timeProvider.GetUtcNow().UtcDateTime, errors);
        if (!errors.IsValid || post is null)
        {
            return ApiProblems.Validation(errors);
        }

        if (post.AchievementId is not null && !AchievementIds.IsKnown(post.AchievementId))
        {
            return InvalidAchievement();
        }

        var result = await sharing.CreatePostAsync(accountId, post, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { Created: true } created } => TypedResults.Created($"/api/v1/me/posts/{created.Post.Id}", created.Post),
            { Value: { } existing } => TypedResults.Ok(existing.Post),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<PostsResponse>, ValidationProblem, ProblemHttpResult>> GetMyPostsAsync(
        [FromQuery] string? kind, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var filter = SharingValidator.NormalizeKindFilter(kind, errors);
        if (!errors.IsValid)
        {
            return ApiProblems.Validation(errors);
        }

        return TypedResults.Ok(await sharing.GetMyPostsAsync(accountId, filter, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> DeletePostAsync(
        Guid id, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        await sharing.DeletePostAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    internal static async Task<Results<Ok<ShowcaseResponse>, ValidationProblem, ProblemHttpResult>> SetShowcaseAsync(
        UpdateShowcaseRequest request, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var ids = SharingValidator.ValidateShowcase(request, errors);
        if (!errors.IsValid || ids is null)
        {
            return ApiProblems.Validation(errors);
        }

        if (!ids.All(AchievementIds.IsKnown))
        {
            return InvalidAchievement();
        }

        var result = await sharing.SetShowcaseAsync(accountId, ids, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } showcase } => TypedResults.Ok(showcase),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<FriendProfileResponse>, ProblemHttpResult>> GetFriendProfileAsync(
        Guid accountId, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var profile = await sharing.GetFriendProfileAsync(ownId, accountId, cancellationToken).ConfigureAwait(false);
        return profile is null ? NotFound() : TypedResults.Ok(profile);
    }

    internal static async Task<Results<Ok<FeedResponse>, ValidationProblem, ProblemHttpResult>> GetFeedAsync(
        [FromQuery] string? before,
        [FromQuery] string? limit,
        ClaimsPrincipal principal,
        ISharingService sharing,
        CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var pageSize = SharingValidator.ValidateFeedLimit(limit, errors);
        if (!errors.IsValid)
        {
            return ApiProblems.Validation(errors);
        }

        FeedCursor? cursor = null;
        if (before is not null)
        {
            if (!FeedCursor.TryDecode(before, out var decoded))
            {
                return ApiProblems.Problem(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidCursor, "El cursor de la actividad no es válido.");
            }

            cursor = decoded;
        }

        return TypedResults.Ok(await sharing.GetFeedAsync(accountId, cursor, pageSize, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<ReactionSummaryDto>, ProblemHttpResult>> SetReactionAsync(
        Guid id, SetReactionRequest request, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        if (SharingNames.ParseReaction(request.Type?.Trim()) is not { } type)
        {
            return ApiProblems.Problem(
                StatusCodes.Status400BadRequest,
                ErrorCodes.InvalidReaction,
                $"La reacción no es válida. Valores admitidos: {string.Join(", ", ReactionTypes.All)}.");
        }

        var result = await sharing.SetReactionAsync(accountId, id, type, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } summary } => TypedResults.Ok(summary),
            _ => ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<Ok<ReactionSummaryDto>, ProblemHttpResult>> RemoveReactionAsync(
        Guid id, ClaimsPrincipal principal, ISharingService sharing, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await sharing.RemoveReactionAsync(accountId, id, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } summary } => TypedResults.Ok(summary),
            _ => ToProblem(result.Failure)
        };
    }

    private static ProblemHttpResult NotFound() =>
        ApiProblems.Problem(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "No existe o no está disponible.");

    private static ProblemHttpResult InvalidAchievement() =>
        ApiProblems.Problem(StatusCodes.Status400BadRequest, ErrorCodes.InvalidAchievement, "El logro no existe.");

    internal static ProblemHttpResult ToProblem(SharingFailure failure) => failure switch
    {
        SharingFailure.UnknownAccount => AccountPrincipal.UnknownAccount(),
        SharingFailure.NotFound => NotFound(),
        SharingFailure.Conflict => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.Conflict, "Ese identificador ya está en uso."),
        SharingFailure.PostLimit => ApiProblems.Problem(
            StatusCodes.Status409Conflict, ErrorCodes.PostLimit, "Se ha alcanzado el máximo de publicaciones."),
        SharingFailure.NotShared => ApiProblems.Problem(
            StatusCodes.Status400BadRequest, ErrorCodes.NotShared, "Solo se pueden mostrar en la vitrina logros compartidos."),
        SharingFailure.OwnPost => ApiProblems.Problem(
            StatusCodes.Status400BadRequest, ErrorCodes.OwnPost, "No puedes reaccionar a tus propias publicaciones."),
        _ => throw new InvalidOperationException($"Resultado de publicaciones inesperado: {failure}.")
    };
}
