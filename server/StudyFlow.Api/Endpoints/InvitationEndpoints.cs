using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Endpoints;

/// <summary>Código de invitación de la cuenta autenticada: <c>/api/v1/invitations</c>.</summary>
public static class InvitationEndpoints
{
    public static RouteGroupBuilder MapInvitationEndpoints(this RouteGroupBuilder api)
    {
        var invitations = api.MapGroup("/invitations")
            .RequireAuthorization()
            .WithTags("Invitations");

        invitations.MapPost("", CreateAsync).RequireRateLimiting(AccountRateLimitOptions.InvitationsPolicy);
        invitations.MapGet("/current", GetCurrentAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        invitations.MapDelete("/current", RevokeCurrentAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);

        return api;
    }

    internal static async Task<Results<Ok<CreateInvitationResponse>, ProblemHttpResult>> CreateAsync(
        ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var invitation = await friends.CreateInvitationAsync(accountId, cancellationToken).ConfigureAwait(false);
        return invitation is null ? AccountPrincipal.UnknownAccount() : TypedResults.Ok(invitation);
    }

    internal static async Task<Results<Ok<InvitationStatusResponse>, ProblemHttpResult>> GetCurrentAsync(
        ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var status = await friends.GetInvitationAsync(accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(status);
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> RevokeCurrentAsync(
        ClaimsPrincipal principal, IFriendsService friends, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        await friends.RevokeInvitationAsync(accountId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
