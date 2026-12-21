using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Sesión de cuenta en <see cref="ISecureStorage"/> (Keychain en iOS, Keystore en Android, DPAPI de usuario en
/// Windows). En <see cref="IPreferences"/> solo van datos no secretos: el id de la última cuenta vinculada y la marca
/// de «sesión cerrada», que garantiza que una sesión cuyo borrado falló no reaparece en el siguiente arranque.
/// </summary>
public sealed class SecureAccountSessionStore(ISecureStorage secureStorage, IPreferences preferences,
    ILogger<SecureAccountSessionStore> logger) : IAccountSessionStore
{
    public const string SessionKey = "account_session_v1";
    public const string LastLinkedAccountKey = "account_last_linked_id";
    /// <summary>true tras cerrar sesión y hasta guardar una sesión nueva: lo que quede en SecureStorage se descarta.</summary>
    public const string SignedOutKey = "account_session_signed_out";

    public async Task<AccountSessionLoadResult> LoadAsync()
    {
        if (IsSignedOut())
        {
            // Se cerró sesión; si el borrado falló entonces, se reintenta ahora y no se lee nada.
            RemoveSession();
            return AccountSessionLoadResult.NoSession;
        }

        string? json;
        try
        {
            json = await secureStorage.GetAsync(SessionKey).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Puede ser transitorio (Keychain bloqueado, Keystore ocupado): no se borra nada y quien llama puede reintentar.
            logger.LogWarning(ex, "No se pudo leer la sesión de cuenta; se conserva para el siguiente intento.");
            return AccountSessionLoadResult.ReadFailed;
        }
        if (string.IsNullOrEmpty(json)) return AccountSessionLoadResult.NoSession;

        try
        {
            var session = JsonSerializer.Deserialize(json, AccountSessionJsonContext.Default.AccountSession);
            if (session is { IsComplete: true }) return AccountSessionLoadResult.Loaded(session);
            logger.LogWarning("La sesión de cuenta guardada está incompleta; se descarta.");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "La sesión de cuenta guardada está corrupta; se descarta.");
        }
        RemoveSession();
        return AccountSessionLoadResult.NoSession;
    }

    /// <summary>Guarda la sesión y quita la marca de «sesión cerrada»; si la marca no se puede quitar, devuelve false.</summary>
    public async Task<bool> SaveAsync(AccountSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            var json = JsonSerializer.Serialize(session, AccountSessionJsonContext.Default.AccountSession);
            await secureStorage.SetAsync(SessionKey, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo guardar la sesión de cuenta en el almacenamiento seguro.");
            return false;
        }
        try
        {
            preferences.Remove(SignedOutKey);
            return true;
        }
        catch (Exception ex)
        {
            // Con la marca puesta la sesión se descartaría al reabrir la app: no se da por guardada.
            logger.LogError(ex, "No se pudo quitar la marca de sesión cerrada.");
            return false;
        }
    }

    /// <summary>Pone primero la marca de «sesión cerrada» y después borra; basta con que una de las dos funcione.</summary>
    public Task ClearAsync()
    {
        var marked = TrySetSignedOut();
        if (!RemoveSession() && !marked)
            logger.LogError("No se pudo borrar la sesión ni marcarla como cerrada; podría reaparecer al reabrir la app.");
        return Task.CompletedTask;
    }

    public Guid? GetLastLinkedAccountId()
    {
        try
        {
            return Guid.TryParse(preferences.Get(LastLinkedAccountKey, string.Empty), out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo leer la última cuenta vinculada.");
            return null;
        }
    }

    public void SetLastLinkedAccountId(Guid accountId)
    {
        try
        {
            preferences.Set(LastLinkedAccountKey, accountId.ToString("D"));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo guardar la última cuenta vinculada.");
        }
    }

    public void ForgetLastLinkedAccountId()
    {
        try
        {
            preferences.Remove(LastLinkedAccountKey);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo olvidar la última cuenta vinculada.");
        }
    }

    private bool IsSignedOut()
    {
        try
        {
            return preferences.Get(SignedOutKey, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo leer la marca de sesión cerrada.");
            return false;
        }
    }

    private bool TrySetSignedOut()
    {
        try
        {
            preferences.Set(SignedOutKey, true);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo marcar la sesión como cerrada.");
            return false;
        }
    }

    private bool RemoveSession()
    {
        try
        {
            secureStorage.Remove(SessionKey);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo borrar la sesión de cuenta del almacenamiento seguro.");
            return false;
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AccountSession))]
internal sealed partial class AccountSessionJsonContext : JsonSerializerContext;
