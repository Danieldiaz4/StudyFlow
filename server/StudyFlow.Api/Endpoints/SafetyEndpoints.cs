using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>
/// Bloqueos (<c>/api/v1/blocks</c>) y reportes (<c>/api/v1/reports</c>). Una cuenta inexistente o sin relación
/// con la propia responde igual (404 <c>account_not_found</c>), nunca 403.
/// </summary>
public static class SafetyEndpoints
{
    public static RouteGroupBuilder MapSafetyEndpoints(this RouteGroupBuilder api)
    {
        var blocks = api.MapGroup("/blocks")
            .RequireAuthorization()
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy)
            .WithTags("Blocks");

        blocks.MapGet("", GetBlockedAsync);
        blocks.MapPut("/{accountId:guid}", BlockAsync);
        blocks.MapDelete("/{accountId:guid}", UnblockAsync);

        api.MapGroup("/reports")
            .RequireAuthorization()
            .WithTags("Reports")
            .MapPost("", ReportAsync)
            .RequireRateLimiting(AccountRateLimitOptions.ReportsPolicy);

        return api;
    }

    internal static async Task<Results<Ok<BlocksResponse>, ProblemHttpResult>> GetBlockedAsync(
        ClaimsPrincipal principal, ISafetyService safety, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        return TypedResults.Ok(await safety.GetBlockedAsync(ownId, cancellationToken).ConfigureAwait(false));
    }

    internal static async Task<Results<Ok<BlockedItem>, ProblemHttpResult>> BlockAsync(
        Guid accountId, ClaimsPrincipal principal, ISafetyService safety, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await safety.BlockAsync(ownId, accountId, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Value: { } blocked } => TypedResults.Ok(blocked),
            _ => FriendEndpoints.ToProblem(result.Failure)
        };
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> UnblockAsync(
        Guid accountId, ClaimsPrincipal principal, ISafetyService safety, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        await safety.UnblockAsync(ownId, accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> ReportAsync(
        CreateReportRequest request, ClaimsPrincipal principal, ISafetyService safety, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var ownId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var accountId = InputValidator.RequireAccountId(request.AccountId, errors);
        var reason = InputValidator.NormalizeReportReason(request.Reason, errors);
        var comment = InputValidator.NormalizeReportComment(request.Comment, reason, errors);
        if (!errors.IsValid || accountId is null || reason is null)
        {
            return ApiProblems.Validation(errors);
        }

        var failure = await safety.ReportAsync(ownId, accountId.Value, reason, comment, cancellationToken)
            .ConfigureAwait(false);
        return failure == FriendsFailure.None ? TypedResults.NoContent() : FriendEndpoints.ToProblem(failure);
    }
}
