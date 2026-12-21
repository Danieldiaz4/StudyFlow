using Microsoft.AspNetCore.Identity;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>Gancho de un solo uso que se ejecuta justo después de la próxima verificación de una contraseña.</summary>
public sealed class PasswordHasherHook
{
    private Action? _afterNextVerify;

    /// <summary>Programa <paramref name="action"/> para la próxima verificación (sustituye cualquier otra pendiente).</summary>
    public void AfterNextVerify(Action action) => Volatile.Write(ref _afterNextVerify, action);

    internal void Run() => Interlocked.Exchange(ref _afterNextVerify, null)?.Invoke();
}

/// <summary>
/// Decorador del hasher real: verifica igual y, después, ejecuta el gancho pendiente. Permite simular, sin depender
/// de tiempos, un cambio de contraseña que ocurre mientras se verifica un acceso.
/// </summary>
internal sealed class HookedPasswordHasher(PasswordHasherHook hook) : IPasswordHasher<AppUser>
{
    private readonly PasswordHasher<AppUser> _inner = new();

    public string HashPassword(AppUser user, string password) => _inner.HashPassword(user, password);

    public PasswordVerificationResult VerifyHashedPassword(AppUser user, string hashedPassword, string providedPassword)
    {
        var result = _inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
        hook.Run();
        return result;
    }
}
