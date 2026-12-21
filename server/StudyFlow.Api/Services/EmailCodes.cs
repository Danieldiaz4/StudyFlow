using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>Generación y hash de los códigos de un solo uso enviados por correo.</summary>
internal static class EmailCodes
{
    public const int Length = 6;
    public const int LifetimeMinutes = 15;

    /// <summary>Intentos por código: al agotarlos, el código queda inservible.</summary>
    public const int MaxFailedAttempts = 5;

    /// <summary>Envíos como mucho por cuenta y finalidad en una ventana (contada desde el primer envío).</summary>
    public const int MaxSendsPerWindow = 5;

    /// <summary>Intentos fallidos acumulados como mucho en una ventana (un reenvío no los reinicia).</summary>
    public const int MaxFailedAttemptsPerWindow = 10;

    /// <summary>
    /// Duración de la ventana de los topes por cuenta y finalidad, desde su primer envío. Compromiso: con 10 fallos por
    /// ventana salen como mucho unos 240 intentos al día por cuenta, y quien conozca un correo solo puede bloquear su
    /// recuperación (agotando envíos o fallos) durante 1 h como mucho.
    /// </summary>
    public const int LimitWindowMinutes = 60;

    public static readonly TimeSpan LimitWindow = TimeSpan.FromMinutes(LimitWindowMinutes);

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(LifetimeMinutes);

    /// <summary>Espera mínima entre envíos por cuenta y finalidad.</summary>
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    /// <summary><c>000000</c>–<c>999999</c> con <see cref="RandomNumberGenerator"/>.</summary>
    public static string Generate() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Fila nueva (sin guardar) con un código recién generado y una ventana que empieza ahora (primer envío); devuelve
    /// también el código en claro.
    /// </summary>
    public static (EmailCode Entity, string Code) Create(Guid accountId, EmailCodePurpose purpose, DateTime nowUtc)
    {
        var code = Generate();
        var entity = new EmailCode
        {
            Id = Guid.CreateVersion7(),
            UserId = accountId,
            Purpose = purpose,
            CodeHash = Hash(purpose, accountId, code),
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc.Add(Lifetime),
            FailedAttempts = 0,
            WindowStartedAtUtc = nowUtc,
            WindowSendCount = 1,
            WindowFailedAttempts = 0
        };

        return (entity, code);
    }

    /// <summary>SHA-256 de <c>"{purpose}:{accountId}:{code}"</c> en hex minúsculas (64 caracteres).</summary>
    public static string Hash(EmailCodePurpose purpose, Guid accountId, string code)
    {
        var input = string.Create(CultureInfo.InvariantCulture, $"{(int)purpose}:{accountId:D}:{code}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>Comparación en tiempo constante de dos hashes hex.</summary>
    public static bool HashesMatch(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));
}
