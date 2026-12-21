using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>Perfil, privacidad y eliminación de la cuenta autenticada: <c>/api/v1/me</c>.</summary>
public static class MeEndpoints
{
    public static RouteGroupBuilder MapMeEndpoints(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me")
            .RequireAuthorization()
            .WithTags("Me");

        me.MapGet("", GetAsync);
        me.MapPut("", UpdateAsync);
        me.MapGet("/privacy", GetPrivacyAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        me.MapPut("/privacy", UpdatePrivacyAsync).RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);
        me.MapPost("/delete", DeleteAsync).RequireRateLimiting(AccountRateLimitOptions.AccountDeletionPolicy);
        me.MapPost("/email-confirmation", RequestEmailConfirmationAsync)
            .RequireRateLimiting(AccountRateLimitOptions.EmailCodesPolicy);
        me.MapPost("/email-confirmation/confirm", ConfirmEmailAsync)
            .RequireRateLimiting(AccountRateLimitOptions.SocialPolicy);

        return api;
    }

    /// <summary>Envía un código de confirmación (202 también dentro de la espera de 60 s, sin enviar nada nuevo).</summary>
    internal static async Task<Results<Accepted, ProblemHttpResult>> RequestEmailConfirmationAsync(
        ClaimsPrincipal principal, IEmailCodeService emailCodes, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var result = await emailCodes.RequestEmailConfirmationAsync(accountId, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            EmailConfirmationRequestResult.Accepted => TypedResults.Accepted((string?)null),
            EmailConfirmationRequestResult.AlreadyConfirmed => ApiProblems.Problem(
                StatusCodes.Status409Conflict, ErrorCodes.EmailAlreadyConfirmed, "El correo ya está confirmado."),
            EmailConfirmationRequestResult.UnknownAccount => AccountPrincipal.UnknownAccount(),
            _ => throw new InvalidOperationException($"Resultado de envío de confirmación inesperado: {result}.")
        };
    }

    /// <summary>Confirma el correo con el código; con el correo ya confirmado responde 200 (idempotente).</summary>
    internal static async Task<Results<Ok<MeResponse>, ValidationProblem, ProblemHttpResult>> ConfirmEmailAsync(
        ConfirmEmailRequest request, ClaimsPrincipal principal, IEmailCodeService emailCodes, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var code = InputValidator.ValidateEmailCode(request.Code, errors);
        if (!errors.IsValid || code is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await emailCodes.ConfirmEmailAsync(accountId, code, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { Status: ConfirmEmailStatus.Confirmed, Me: { } me } => TypedResults.Ok(me),
            { Status: ConfirmEmailStatus.InvalidCode } => ApiProblems.InvalidEmailCode(),
            _ => AccountPrincipal.UnknownAccount()
        };
    }

    internal static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> GetAsync(
        ClaimsPrincipal principal, IAccountService accounts, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var me = await accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
        return me is null ? AccountPrincipal.UnknownAccount() : TypedResults.Ok(me);
    }

    internal static async Task<Results<Ok<MeResponse>, ValidationProblem, ProblemHttpResult>> UpdateAsync(
        UpdateMeRequest request, ClaimsPrincipal principal, IAccountService accounts, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var displayName = InputValidator.NormalizeDisplayName(request.DisplayName, errors);
        if (!errors.IsValid || displayName is null)
        {
            return ApiProblems.Validation(errors);
        }

        var me = await accounts.UpdateDisplayNameAsync(accountId, displayName, cancellationToken).ConfigureAwait(false);
        return me is null ? AccountPrincipal.UnknownAccount() : TypedResults.Ok(me);
    }

    internal static async Task<Results<Ok<PrivacyResponse>, ProblemHttpResult>> GetPrivacyAsync(
        ClaimsPrincipal principal, IAccountService accounts, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var privacy = await accounts.GetPrivacyAsync(accountId, cancellationToken).ConfigureAwait(false);
        return privacy is null ? AccountPrincipal.UnknownAccount() : TypedResults.Ok(privacy);
    }

    internal static async Task<Results<Ok<PrivacyResponse>, ValidationProblem, ProblemHttpResult>> UpdatePrivacyAsync(
        UpdatePrivacyRequest request, ClaimsPrincipal principal, IAccountService accounts, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var accepts = InputValidator.RequireAcceptsFriendRequests(request.AcceptsFriendRequests, errors);
        if (!errors.IsValid || accepts is null)
        {
            return ApiProblems.Validation(errors);
        }

        var privacy = await accounts.UpdatePrivacyAsync(
                accountId, accepts.Value, request.AutoShareAchievements, request.AutoShareWeeklyGoals, cancellationToken)
            .ConfigureAwait(false);
        return privacy is null ? AccountPrincipal.UnknownAccount() : TypedResults.Ok(privacy);
    }

    /// <summary>
    /// Elimina la cuenta tras verificar la contraseña. La cuenta bloqueada por intentos responde 423 (no 401 como
    /// en <c>/auth/login</c>): con un token válido, un 401 haría que la app cerrara la sesión.
    /// </summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> DeleteAsync(
        DeleteAccountRequest request, ClaimsPrincipal principal, IAccountService accounts, CancellationToken cancellationToken)
    {
        if (!AccountPrincipal.TryGetAccountId(principal, out var accountId))
        {
            return AccountPrincipal.UnknownAccount();
        }

        var errors = new ValidationErrors();
        var password = InputValidator.RequirePassword(request.Password, errors);
        if (!errors.IsValid || password is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await accounts.DeleteAccountAsync(accountId, password, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            DeleteAccountResult.Deleted => TypedResults.NoContent(),
            DeleteAccountResult.UnknownAccount => AccountPrincipal.UnknownAccount(),
            DeleteAccountResult.InvalidPassword => ApiProblems.Problem(
                StatusCodes.Status400BadRequest, ErrorCodes.InvalidPassword, "La contraseña no es correcta."),
            DeleteAccountResult.LockedOut => ApiProblems.Problem(
                StatusCodes.Status423Locked, ErrorCodes.LockedOut,
                "La cuenta está bloqueada temporalmente. Inténtalo más tarde."),
            _ => throw new InvalidOperationException($"Resultado de eliminación inesperado: {result}.")
        };
    }
}
