using Microsoft.AspNetCore.Http.HttpResults;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;
using StudyFlow.Api.Validation;

namespace StudyFlow.Api.Endpoints;

/// <summary>Alta, acceso, renovación y cierre de sesión: <c>/api/v1/auth/*</c>.</summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth")
            .AllowAnonymous()
            .WithTags("Auth");

        // Cubos separados: los intentos de acceso no agotan el cupo de renovar o cerrar sesión.
        auth.MapPost("/register", RegisterAsync).RequireRateLimiting(AuthRateLimitOptions.CredentialsPolicy);
        auth.MapPost("/login", LoginAsync).RequireRateLimiting(AuthRateLimitOptions.CredentialsPolicy);
        auth.MapPost("/refresh", RefreshAsync).RequireRateLimiting(AuthRateLimitOptions.SessionPolicy);
        auth.MapPost("/logout", LogoutAsync).RequireRateLimiting(AuthRateLimitOptions.SessionPolicy);
        // Recuperación: mismo cubo por IP que el acceso (frena la adivinación de códigos y el envío masivo).
        auth.MapPost("/password-reset", RequestPasswordResetAsync).RequireRateLimiting(AuthRateLimitOptions.CredentialsPolicy);
        auth.MapPost("/password-reset/confirm", ConfirmPasswordResetAsync).RequireRateLimiting(AuthRateLimitOptions.CredentialsPolicy);

        return api;
    }

    /// <summary>202 sin cuerpo exista o no la cuenta: la respuesta no revela qué correos están registrados.</summary>
    internal static async Task<Results<Accepted, ValidationProblem>> RequestPasswordResetAsync(
        PasswordResetRequest request, IEmailCodeService emailCodes, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var email = InputValidator.NormalizeEmail(request.Email, errors);
        if (!errors.IsValid || email is null)
        {
            return ApiProblems.Validation(errors);
        }

        await emailCodes.RequestPasswordResetAsync(email, cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// Cambia la contraseña con el código y cierra la sesión en todos los dispositivos. Un email sin cuenta responde
    /// igual que un código erróneo (<c>invalid_code</c>).
    /// </summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> ConfirmPasswordResetAsync(
        PasswordResetConfirmRequest request, IEmailCodeService emailCodes, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var email = InputValidator.NormalizeEmail(request.Email, errors);
        var code = InputValidator.ValidateEmailCode(request.Code, errors);
        var newPassword = InputValidator.ValidatePassword(request.NewPassword, errors, "newPassword");
        if (!errors.IsValid || email is null || code is null || newPassword is null)
        {
            return ApiProblems.Validation(errors);
        }

        var reset = await emailCodes.ResetPasswordAsync(email, code, newPassword, cancellationToken).ConfigureAwait(false);
        return reset ? TypedResults.NoContent() : ApiProblems.InvalidEmailCode();
    }

    internal static async Task<Results<Created<AuthResponse>, ValidationProblem, ProblemHttpResult>> RegisterAsync(
        RegisterRequest request, IAuthService authService, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var email = InputValidator.NormalizeEmail(request.Email, errors);
        var password = InputValidator.ValidatePassword(request.Password, errors);
        var displayName = InputValidator.NormalizeDisplayName(request.DisplayName, errors);
        var deviceName = InputValidator.NormalizeDeviceName(request.DeviceName, errors);
        if (!errors.IsValid || email is null || password is null || displayName is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await authService
            .RegisterAsync(email, password, displayName, deviceName, cancellationToken)
            .ConfigureAwait(false);

        return result switch
        {
            { Response: { } response } => TypedResults.Created("/api/v1/me", response),
            { Failure: AuthFailure.Validation, Errors: { } fieldErrors } =>
                ApiProblems.Validation(new Dictionary<string, string[]>(fieldErrors)),
            { Failure: AuthFailure.EmailTaken } => ApiProblems.Problem(
                StatusCodes.Status409Conflict, ErrorCodes.EmailTaken, "El email ya está registrado."),
            _ => throw new InvalidOperationException($"Resultado de alta inesperado: {result.Failure}.")
        };
    }

    internal static async Task<Results<Ok<AuthResponse>, ValidationProblem, ProblemHttpResult>> LoginAsync(
        LoginRequest request, IAuthService authService, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var email = InputValidator.NormalizeEmail(request.Email, errors);
        var password = InputValidator.RequirePassword(request.Password, errors);
        var deviceName = InputValidator.NormalizeDeviceName(request.DeviceName, errors);
        if (!errors.IsValid || email is null || password is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await authService
            .LoginAsync(email, password, deviceName, cancellationToken)
            .ConfigureAwait(false);

        return result switch
        {
            { Response: { } response } => TypedResults.Ok(response),
            { Failure: AuthFailure.LockedOut } => ApiProblems.Unauthorized(
                ErrorCodes.LockedOut, "La cuenta está bloqueada temporalmente. Inténtalo más tarde."),
            _ => ApiProblems.Unauthorized(ErrorCodes.InvalidCredentials, "Email o contraseña incorrectos.")
        };
    }

    internal static async Task<Results<Ok<AuthResponse>, ValidationProblem, ProblemHttpResult>> RefreshAsync(
        RefreshRequest request, IAuthService authService, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var token = InputValidator.RequireRefreshToken(request.RefreshToken, errors);
        if (!errors.IsValid || token is null)
        {
            return ApiProblems.Validation(errors);
        }

        var result = await authService.RefreshAsync(token, cancellationToken).ConfigureAwait(false);
        return result.Response is { } response
            ? TypedResults.Ok(response)
            : ApiProblems.Unauthorized(ErrorCodes.InvalidRefreshToken, "La sesión no es válida o ha caducado.");
    }

    internal static async Task<Results<NoContent, ValidationProblem>> LogoutAsync(
        LogoutRequest request, IAuthService authService, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var token = InputValidator.RequireRefreshToken(request.RefreshToken, errors);
        if (!errors.IsValid || token is null)
        {
            return ApiProblems.Validation(errors);
        }

        await authService.LogoutAsync(token, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
