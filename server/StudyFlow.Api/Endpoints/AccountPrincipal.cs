using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.IdentityModel.JsonWebTokens;
using StudyFlow.Api.Contracts;

namespace StudyFlow.Api.Endpoints;

/// <summary>Identidad de la cuenta autenticada: sale solo del claim <c>sub</c> del token de acceso.</summary>
internal static class AccountPrincipal
{
    public static bool TryGetAccountId(ClaimsPrincipal principal, out Guid accountId) =>
        Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out accountId);

    /// <summary>Token válido de una cuenta que ya no existe (o sin <c>sub</c>): se trata como no autenticado.</summary>
    public static ProblemHttpResult UnknownAccount() =>
        ApiProblems.Unauthorized(ErrorCodes.Unauthorized, "Se requiere autenticación.");
}
