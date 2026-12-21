using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Interruptores de fallo compartidos con el servicio de tokens de la instancia de pruebas.</summary>
public sealed class TokenFaults
{
    private int _failRefreshTokenGeneration;

    /// <summary>Si es <c>true</c>, generar un token de refresco lanza una excepción (fallo interno simulado).</summary>
    public bool FailRefreshTokenGeneration
    {
        get => Volatile.Read(ref _failRefreshTokenGeneration) == 1;
        set => Volatile.Write(ref _failRefreshTokenGeneration, value ? 1 : 0);
    }
}

/// <summary>Decorador de <see cref="ITokenService"/> que puede fallar al emitir el token de refresco.</summary>
internal sealed class FaultInjectingTokenService(ITokenService inner, TokenFaults faults) : ITokenService
{
    /// <summary>Mensaje interno del fallo simulado: no debe aparecer nunca en una respuesta HTTP.</summary>
    public const string InternalFailureMessage = "secreto-interno-del-servidor-42";

    public AccessToken CreateAccessToken(Guid accountId, string? securityStamp) =>
        inner.CreateAccessToken(accountId, securityStamp);

    public string GenerateRefreshToken()
    {
        if (faults.FailRefreshTokenGeneration)
        {
            throw new InvalidOperationException(InternalFailureMessage);
        }

        return inner.GenerateRefreshToken();
    }

    public byte[] HashRefreshToken(string refreshToken) => inner.HashRefreshToken(refreshToken);
}
