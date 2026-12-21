using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>
/// Singleton a propósito: conserva en memoria la sesión de cuenta y el acceso pendiente de confirmar. No usa la red al
/// arrancar ni toca SQLite.
/// <para>
/// Concurrencia: <see cref="_gate"/> protege la sesión en memoria y en el almacén y solo se retiene durante operaciones
/// locales cortas, nunca durante una petición HTTP. <see cref="_refreshGate"/> serializa las renovaciones para que dos
/// llamadas simultáneas no roten dos veces el token de refresco. Una renovación, una vez enviada, no se cancela y siempre
/// aplica su resultado bajo <see cref="_gate"/>, y solo si la sesión sigue siendo aquella con la que empezó: si entretanto
/// se cerró sesión o se entró con otra cuenta, descarta el token nuevo y lo revoca. Así cerrar sesión no espera a una
/// renovación en curso y esa renovación no puede volver a guardar la sesión cerrada.
/// </para>
/// <para>
/// Las revocaciones remotas son de mejor esfuerzo: se lanzan en segundo plano dentro del servicio (sin token del
/// llamador), su fallo solo se registra y el método que las inicia no las espera.
/// </para>
/// <para>
/// <see cref="AccountChanged"/> se lanza siempre fuera de <see cref="_gate"/>, después de que la sesión en memoria ya
/// refleje el cambio: quien lo reciba y lea <see cref="CurrentAccountId"/> ve la cuenta nueva.
/// </para>
/// </summary>
/// <param name="signOutHook">
/// Trabajo previo al cierre de sesión o al cambio de cuenta (salir de la sala de estudio en el servidor). Es una fábrica para
/// no crear una dependencia circular (el servicio de salas depende de este) y para no construirlo hasta que haga falta.
/// </param>
public sealed class AccountService(Conexion api, IAccountSessionStore store, TimeProvider time, ILogger<AccountService> logger,
    Func<IAccountSignOutHook?>? signOutHook = null)
    : IAccountService, IAuthenticatedApiCaller
{
    /// <summary>Se renueva el token de acceso si caduca antes de este margen.</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(1);

    /// <summary>Tiempo máximo que el cierre de sesión espera a <see cref="IAccountSignOutHook"/>.</summary>
    public static readonly TimeSpan SignOutHookTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Tiempo que se retiene en memoria un acceso pendiente de confirmar.</summary>
    public static readonly TimeSpan PendingSwitchLifetime = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Lock _backgroundLock = new();
    private readonly HashSet<Task> _background = [];
    private AccountSession? _session;
    private bool _loaded;
    private PendingAccountSwitch? _pending;

    public event EventHandler? AccountChanged;

    public Guid? CurrentAccountId => Volatile.Read(ref _session)?.AccountId;

    /// <summary>No lanza por fallos del almacén: si no se pudo leer, devuelve null y la siguiente llamada vuelve a leer.</summary>
    public async Task<AccountInfo?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        (await GetSessionAsync(cancellationToken).ConfigureAwait(false)).Session?.ToInfo();

    public async Task<AccountResult> RegisterAsync(string email, string password, string displayName,
        bool confirmAccountSwitch = false, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = AccountRules.NormalizeEmail(email);
        var normalizedName = AccountRules.NormalizeDisplayName(displayName);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Email, AccountRules.ValidateEmail(normalizedEmail));
        AddError(errors, AccountFields.Password, AccountRules.ValidatePassword(password));
        AddError(errors, AccountFields.DisplayName, AccountRules.ValidateDisplayName(normalizedName));
        if (errors.Count > 0) return Invalid(errors);

        // El alta siempre crea otra cuenta: se confirma antes de llamar al servidor.
        if (!confirmAccountSwitch && store.GetLastLinkedAccountId() is not null)
            return AccountResult.Failure(AccountResultStatus.AccountSwitchRequired);

        DiscardPending();
        AuthResponse response;
        try
        {
            response = await api.RegisterAsync(new RegisterRequest(normalizedEmail, password, normalizedName), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            return FromApiError(ex);
        }
        return await CommitAsync(response).ConfigureAwait(false);
    }

    public async Task<AccountResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = AccountRules.NormalizeEmail(email);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Email, AccountRules.ValidateEmail(normalizedEmail));
        AddError(errors, AccountFields.Password, ValidateEnteredPassword(password));
        if (errors.Count > 0) return Invalid(errors);

        DiscardPending();
        AuthResponse response;
        try
        {
            response = await api.LoginAsync(new LoginRequest(normalizedEmail, password), cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            return FromApiError(ex);
        }

        var lastLinked = store.GetLastLinkedAccountId();
        if (lastLinked is null || lastLinked == response.AccountId)
            return await CommitAsync(response).ConfigureAwait(false);

        // Otra cuenta: nada se guarda hasta que el usuario confirme.
        var pending = new PendingAccountSwitch(response, time.GetUtcNow() + PendingSwitchLifetime);
        if (Interlocked.Exchange(ref _pending, pending) is { } replaced) RevokeInBackground(replaced.Response.RefreshToken);
        return new AccountResult { Status = AccountResultStatus.AccountSwitchRequired, PendingSwitch = pending };
    }

    public async Task<AccountResult> ConfirmAccountSwitchAsync(PendingAccountSwitch pending, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, pending), pending))
            return AccountResult.Failure(AccountResultStatus.AccountSwitchExpired);
        if (time.GetUtcNow() >= pending.ExpiresAtUtc)
        {
            RevokeInBackground(pending.Response.RefreshToken);
            return AccountResult.Failure(AccountResultStatus.AccountSwitchExpired);
        }
        return await CommitAsync(pending.Response).ConfigureAwait(false);
    }

    /// <summary>Descarta el acceso pendiente al momento; la revocación remota sigue en segundo plano.</summary>
    public Task CancelAccountSwitchAsync(PendingAccountSwitch pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, pending), pending))
            RevokeInBackground(pending.Response.RefreshToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Cierra la sesión local y devuelve: solo espera a <see cref="_gate"/>, que nunca se retiene durante una petición.
    /// Una renovación en curso no se espera: al terminar comprobará bajo <see cref="_gate"/> que su sesión ya no es la
    /// vigente, no guardará nada y revocará el token que haya recibido. La revocación de la sesión cerrada va en segundo plano.
    /// Es una orden explícita del usuario: aunque el almacén no se pueda leer, se marca la sesión como cerrada (para que
    /// no reaparezca cuando vuelva a leerse); en ese caso no hay token que revocar y caducará en el servidor.
    /// </summary>
    public async Task LogoutAsync()
    {
        await RunSignOutHookAsync(null).ConfigureAwait(false);
        AccountSession? previous;
        // Sin CancellationToken: el cierre local no se puede interrumpir.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            previous = await LoadSessionLockedAsync().ConfigureAwait(false);
            await ClearLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        DiscardPending();
        RaiseAccountChanged(AccountChangeReason.SignedOut);
        if (previous is not null) RevokeInBackground(previous.RefreshToken);
    }

    public async Task<AccountResult> UpdateDisplayNameAsync(string displayName, CancellationToken cancellationToken = default)
    {
        var normalizedName = AccountRules.NormalizeDisplayName(displayName);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.DisplayName, AccountRules.ValidateDisplayName(normalizedName));
        if (errors.Count > 0) return Invalid(errors);

        var call = await CallAuthenticatedAsync(
            (token, ct) => api.UpdateMeAsync(token, new UpdateProfileRequest(normalizedName), ct),
            cancellationToken).ConfigureAwait(false);
        if (call.SessionFailure is { } sessionFailure) return AccountResult.Failure(sessionFailure);
        if (call.ApiError is { } apiError) return FromApiError(apiError);
        var profile = call.Value!;
        return await ApplyToSessionAsync(profile.AccountId,
            s => s with { Email = profile.Email, DisplayName = profile.DisplayName, EmailConfirmed = profile.EmailConfirmed },
            "nombre visible").ConfigureAwait(false);
    }

    public async Task<AccountResult> RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = AccountRules.NormalizeEmail(email);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Email, AccountRules.ValidateEmail(normalizedEmail));
        if (errors.Count > 0) return Invalid(errors);

        try
        {
            await api.RequestPasswordResetAsync(new PasswordResetRequest(normalizedEmail), cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            return FromApiError(ex);
        }
        return new AccountResult { Status = AccountResultStatus.Success };
    }

    /// <summary>
    /// La petición, una vez enviada, no usa <paramref name="cancellationToken"/> (la acota el timeout de Conexion): si el
    /// servidor cambia la contraseña, ya revocó las sesiones de la cuenta y el cierre local debe aplicarse.
    /// </summary>
    public async Task<AccountResult> ResetPasswordAsync(string email, string code, string newPassword,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = AccountRules.NormalizeEmail(email);
        var normalizedCode = AccountRules.NormalizeCode(code);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Email, AccountRules.ValidateEmail(normalizedEmail));
        AddError(errors, AccountFields.Code, AccountRules.ValidateCode(normalizedCode));
        AddError(errors, AccountFields.NewPassword, AccountRules.ValidatePassword(newPassword));
        if (errors.Count > 0) return Invalid(errors);

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await api.ConfirmPasswordResetAsync(new PasswordResetConfirmRequest(normalizedEmail, normalizedCode, newPassword),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            return FromApiError(ex);
        }

        var cleared = await CloseSessionOfEmailAsync(normalizedEmail).ConfigureAwait(false);
        if (cleared) logger.LogInformation("Contraseña cambiada con un código; se cerró la sesión local de esa cuenta.");
        else logger.LogInformation("Contraseña cambiada con un código; la sesión de este dispositivo no era de esa cuenta y se conserva.");
        return new AccountResult { Status = AccountResultStatus.Success };
    }

    public async Task<AccountResult> RequestEmailConfirmationAsync(CancellationToken cancellationToken = default)
    {
        var call = await CallAuthenticatedAsync(async (token, ct) =>
        {
            try
            {
                await api.RequestEmailConfirmationAsync(token, ct).ConfigureAwait(false);
                return false;
            }
            catch (ApiException ex) when (ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.EmailAlreadyConfirmed))
            {
                return true;
            }
        }, cancellationToken).ConfigureAwait(false);
        if (call.SessionFailure is { } sessionFailure) return AccountResult.Failure(sessionFailure);
        if (call.ApiError is { } apiError) return FromApiError(apiError);

        var alreadyConfirmed = call.Value;
        if (alreadyConfirmed) logger.LogInformation("El correo ya estaba confirmado; se marca la sesión.");
        return await ApplyToSessionAsync(call.AccountId!.Value,
            alreadyConfirmed ? s => s with { EmailConfirmed = true } : null, "correo confirmado").ConfigureAwait(false);
    }

    public async Task<AccountResult> ConfirmEmailAsync(string code, CancellationToken cancellationToken = default)
    {
        var normalizedCode = AccountRules.NormalizeCode(code);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Code, AccountRules.ValidateCode(normalizedCode));
        if (errors.Count > 0) return Invalid(errors);

        var call = await CallAuthenticatedAsync(
            (token, ct) => api.ConfirmEmailAsync(token, normalizedCode, ct), cancellationToken).ConfigureAwait(false);
        if (call.SessionFailure is { } sessionFailure) return AccountResult.Failure(sessionFailure);
        if (call.ApiError is { } apiError) return FromApiError(apiError);
        var profile = call.Value!;
        // Un 200 de este endpoint significa que el correo está confirmado, diga lo que diga el campo.
        return await ApplyToSessionAsync(profile.AccountId,
            s => s with { Email = profile.Email, DisplayName = profile.DisplayName, EmailConfirmed = true },
            "correo confirmado").ConfigureAwait(false);
    }

    /// <summary>
    /// Aplica a la sesión vigente un cambio que el servidor ya hizo (sin <paramref name="update"/>, solo la lee). El tramo
    /// local no se cancela para no dejarla desfasada. Si mientras tanto se cerró sesión o se cambió de cuenta, no se
    /// resucita ni se pisa nada: devuelve <see cref="AccountResultStatus.NotSignedIn"/>.
    /// </summary>
    private async Task<AccountResult> ApplyToSessionAsync(Guid accountId, Func<AccountSession, AccountSession>? update,
        string change)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var current = await LoadSessionLockedAsync().ConfigureAwait(false);
            if (current is null || current.AccountId != accountId)
                return AccountResult.Failure(AccountResultStatus.NotSignedIn);
            if (update is null) return AccountResult.Success(current.ToInfo());
            var updated = KeepEmailConfirmation(update(current), current);
            if (!await store.SaveAsync(updated).ConfigureAwait(false))
                logger.LogWarning("El cambio ({Change}) se aplicó en el servidor pero no se pudo guardar en local.", change);
            Volatile.Write(ref _session, updated);
            return AccountResult.Success(updated.ToInfo());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Tras cambiar la contraseña de <paramref name="email"/>: el servidor ya revocó sus sesiones, así que se cierra la
    /// local si es de ese correo (con <see cref="AccountChangeReason.SessionExpired"/>) y se descarta un acceso pendiente a
    /// esa cuenta sin revocarlo. Devuelve si se cerró la sesión.
    /// </summary>
    private async Task<bool> CloseSessionOfEmailAsync(string email)
    {
        if (Volatile.Read(ref _pending) is { } pending && IsSameEmail(pending.Response.Email, email))
            Interlocked.CompareExchange(ref _pending, null, pending);

        var current = (await GetSessionAsync(CancellationToken.None).ConfigureAwait(false)).Session;
        if (current is null || !IsSameEmail(current.Email, email)) return false;
        // Sus tokens ya no valen: el trabajo previo al cierre no llama a la API (la salida de la sala queda pendiente).
        await RunSignOutHookAsync(null, sessionRevoked: true).ConfigureAwait(false);
        return await ClearIfCurrentAsync(s => s.AccountId == current.AccountId).ConfigureAwait(false);
    }

    /// <summary>
    /// La confirmación del correo no se deshace: una respuesta de la misma cuenta que llega con EmailConfirmed=false (p. ej.
    /// una renovación o un acceso enviados antes de confirmar) conserva el true de la sesión vigente.
    /// </summary>
    internal static AccountSession KeepEmailConfirmation(AccountSession next, AccountSession? current) =>
        !next.EmailConfirmed && current is { EmailConfirmed: true } && current.AccountId == next.AccountId
            ? next with { EmailConfirmed = true }
            : next;

    private static bool IsSameEmail(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    public Task<AccessTokenResult> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        GetAccessTokenCoreAsync(null, cancellationToken);

    /// <summary>
    /// La petición, una vez enviada, no usa <paramref name="cancellationToken"/> (la acota el timeout de Conexion): si el
    /// servidor borra la cuenta, el cierre local debe aplicarse. No revoca la sesión remota: el servidor ya la borró.
    /// </summary>
    public async Task<AccountResult> DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        AddError(errors, AccountFields.Password, ValidateEnteredPassword(password));
        if (errors.Count > 0) return Invalid(errors);

        var call = await CallAuthenticatedAsync(async (token, _) =>
        {
            await api.DeleteAccountAsync(token, password, CancellationToken.None).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (call.SessionFailure is { } sessionFailure) return AccountResult.Failure(sessionFailure);
        if (call.ApiError is { } apiError) return FromApiError(apiError);
        var deletedAccountId = call.AccountId!.Value;

        bool cleared;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // Solo se cierra la sesión si sigue siendo la de la cuenta eliminada (no una posterior).
            var current = await LoadSessionLockedAsync().ConfigureAwait(false);
            cleared = current?.AccountId == deletedAccountId;
            if (cleared) await ClearLockedAsync().ConfigureAwait(false);
            if (store.GetLastLinkedAccountId() == deletedAccountId) store.ForgetLastLinkedAccountId();
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation("Cuenta eliminada en el servidor; sesión local cerrada: {Cleared}.", cleared);
        if (cleared) RaiseAccountChanged(AccountChangeReason.AccountDeleted);
        return new AccountResult { Status = AccountResultStatus.Success };
    }

    /// <summary>
    /// Espera a que terminen las revocaciones y renovaciones lanzadas en segundo plano (pruebas y diagnóstico).
    /// Nunca falla: esas tareas capturan y registran sus errores.
    /// </summary>
    internal async Task WhenBackgroundIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_backgroundLock) running = _background.Where(t => !t.IsCompleted).ToArray();
            if (running.Length == 0) return;
            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Con <paramref name="rejectedToken"/> fuerza la renovación si ese sigue siendo el token vigente
    /// (el servidor lo rechazó); si otra llamada ya lo renovó, devuelve el nuevo sin rotar otra vez.
    /// La renovación no usa <paramref name="cancellationToken"/>: si el llamador cancela, deja de esperar pero la
    /// renovación termina y guarda su resultado (el servidor ya habrá invalidado el token anterior).
    /// </summary>
    private async Task<AccessTokenResult> GetAccessTokenCoreAsync(string? rejectedToken, CancellationToken cancellationToken)
    {
        var loaded = await GetSessionAsync(cancellationToken).ConfigureAwait(false);
        // Almacén ilegible: no se sabe si hay sesión. Se informa sin borrar nada; la siguiente llamada vuelve a leer.
        if (loaded.Status == AccountSessionLoadStatus.ReadFailed) return new(AccountResultStatus.StorageFailed, null);
        var session = loaded.Session;
        if (session is null) return new(AccountResultStatus.NotSignedIn, null);
        if (!NeedsRefresh(session, rejectedToken)) return TokenOf(session);

        var refresh = RunInBackground(() => RefreshAsync(rejectedToken));
        return await refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renovación completa, sin token del llamador. No lanza: un fallo inesperado se registra.</summary>
    private async Task<AccessTokenResult> RefreshAsync(string? rejectedToken)
    {
        try
        {
            await _refreshGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Otra renovación puede haber terminado mientras se esperaba: se comprueba otra vez.
                var loaded = await GetSessionAsync(CancellationToken.None).ConfigureAwait(false);
                if (loaded.Status == AccountSessionLoadStatus.ReadFailed) return new(AccountResultStatus.StorageFailed, null);
                var session = loaded.Session;
                if (session is null) return new(AccountResultStatus.NotSignedIn, null);
                if (!NeedsRefresh(session, rejectedToken)) return TokenOf(session);
                return await RefreshSessionAsync(session).ConfigureAwait(false);
            }
            finally
            {
                _refreshGate.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fallo inesperado al renovar la sesión de cuenta; se conserva la sesión.");
            return new(AccountResultStatus.ServerUnavailable, null);
        }
    }

    /// <summary>Requiere <see cref="_refreshGate"/>.</summary>
    private async Task<AccessTokenResult> RefreshSessionAsync(AccountSession session)
    {
        AuthResponse response;
        try
        {
            response = await api.RefreshAsync(session.RefreshToken, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.IsRejectedWith(ApiErrorCodes.InvalidRefreshToken))
        {
            // Rechazo explícito de nuestra API: la sesión ya no existe en el servidor.
            logger.LogInformation("El servidor rechazó el token de refresco; se cierra la sesión local.");
            return await ClearIfCurrentAsync(session).ConfigureAwait(false)
                ? new(AccountResultStatus.SessionExpired, null)
                : new(AccountResultStatus.NotSignedIn, null);
        }
        catch (ApiException ex)
        {
            // Sin red, servidor caído o parado (también un 401/403 sin el code esperado): se conserva la sesión.
            return new(FromApiError(ex).Status, null);
        }

        if (response.AccountId != session.AccountId)
        {
            logger.LogError("La renovación devolvió otra cuenta; se cierra la sesión local.");
            await ClearIfCurrentAsync(session).ConfigureAwait(false);
            RevokeInBackground(response.RefreshToken);
            return new(AccountResultStatus.SessionExpired, null);
        }
        return await ApplyRefreshAsync(session, AccountSession.From(response)).ConfigureAwait(false);
    }

    /// <summary>Guarda la sesión renovada solo si <paramref name="start"/> sigue siendo la vigente; si no, la revoca.</summary>
    private async Task<AccessTokenResult> ApplyRefreshAsync(AccountSession start, AccountSession refreshed)
    {
        bool applied;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = await LoadSessionLockedAsync().ConfigureAwait(false);
            applied = IsSameSession(current, start);
            if (applied)
            {
                // Una renovación enviada antes de confirmar el correo puede traer EmailConfirmed=false: no se deshace.
                refreshed = KeepEmailConfirmation(refreshed, current);
                // El token anterior ya no vale: se guarda el nuevo antes de usarlo. Si falla, sigue en memoria esta ejecución.
                if (!await store.SaveAsync(refreshed).ConfigureAwait(false))
                    logger.LogWarning("No se pudo guardar el token renovado; la sesión solo dura hasta cerrar la app.");
                Volatile.Write(ref _session, refreshed);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (applied) return TokenOf(refreshed);
        logger.LogInformation("La sesión cambió durante la renovación; se descarta y se revoca el token nuevo.");
        RevokeInBackground(refreshed.RefreshToken);
        return new(AccountResultStatus.NotSignedIn, null);
    }

    /// <summary>
    /// Llama con el token vigente y, si el servidor lo rechaza de forma explícita (401 <c>unauthorized</c>), renueva una
    /// vez y reintenta. Un segundo rechazo explícito cierra la sesión; cualquier otro fallo la conserva.
    /// </summary>
    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default) =>
        CallAuthenticatedCoreAsync(null, call, cancellationToken);

    /// <summary>
    /// Como la sobrecarga sin cuenta, pero cada intento (también el posterior a renovar) comprueba que el token es de
    /// <paramref name="expectedAccountId"/>; si no, devuelve un fallo de cuenta distinta sin ejecutar <paramref name="call"/>.
    /// </summary>
    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Guid expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken = default) =>
        CallAuthenticatedCoreAsync(expectedAccountId, call, cancellationToken);

    private async Task<AuthenticatedCallResult<T>> CallAuthenticatedCoreAsync<T>(Guid? expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        string? rejected = null;
        Guid? accountId = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetAccessTokenCoreAsync(rejected, cancellationToken).ConfigureAwait(false);
            if (!token.IsSuccess || token.AccountId is not { } tokenAccount)
                return AuthenticatedCallResult<T>.FromSessionFailure(
                    token.IsSuccess ? AccountResultStatus.NotSignedIn : token.Status, accountId);
            if (expectedAccountId is { } expected && tokenAccount != expected)
            {
                logger.LogInformation("La cuenta cambió antes de la llamada autenticada; no se envía.");
                return AuthenticatedCallResult<T>.FromAccountMismatch(tokenAccount);
            }
            accountId = tokenAccount;
            try
            {
                var value = await call(token.AccessToken!, cancellationToken).ConfigureAwait(false);
                return AuthenticatedCallResult<T>.Success(tokenAccount, value);
            }
            catch (ApiException ex) when (ex.IsRejectedWith(ApiErrorCodes.Unauthorized))
            {
                rejected = token.AccessToken;
            }
            catch (ApiException ex)
            {
                return AuthenticatedCallResult<T>.FromApiError(tokenAccount, ex);
            }
        }

        logger.LogInformation("El servidor rechazó el token recién renovado; se cierra la sesión local.");
        var cleared = await ClearIfCurrentAsync(s => s.AccessToken == rejected).ConfigureAwait(false);
        return AuthenticatedCallResult<T>.FromSessionFailure(
            cleared ? AccountResultStatus.SessionExpired : AccountResultStatus.NotSignedIn, accountId);
    }

    private static AccessTokenResult TokenOf(AccountSession session) =>
        new(AccountResultStatus.Success, session.AccessToken) { AccountId = session.AccountId };

    /// <summary>Avisa del cambio de cuenta. Llamar siempre fuera de <see cref="_gate"/>; un suscriptor que falla no lo interrumpe.</summary>
    private void RaiseAccountChanged(AccountChangeReason reason)
    {
        if (AccountChanged is not { } handlers) return;
        var args = new AccountChangedEventArgs(reason);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Un suscriptor de AccountChanged falló.");
            }
        }
    }

    /// <summary>
    /// Mejor esfuerzo, antes de cerrar la sesión vigente o de sustituirla por <paramref name="nextAccountId"/> (si es otra
    /// cuenta): espera a <see cref="IAccountSignOutHook"/> como mucho <see cref="SignOutHookTimeout"/>. Nunca lanza. Con
    /// <paramref name="sessionRevoked"/> el servidor ya revocó la sesión y se usa
    /// <see cref="IAccountSignOutHook.OnSessionRevokedAsync"/>, que no llama a la API.
    /// </summary>
    private async Task RunSignOutHookAsync(Guid? nextAccountId, bool sessionRevoked = false)
    {
        if (signOutHook is null) return;
        try
        {
            var current = (await GetSessionAsync(CancellationToken.None).ConfigureAwait(false)).Session?.AccountId;
            if (current is not { } accountId || accountId == nextAccountId) return;
            if (signOutHook() is not { } hook) return;
            using var timeout = new CancellationTokenSource(SignOutHookTimeout, time);
            var work = sessionRevoked
                ? hook.OnSessionRevokedAsync(accountId, timeout.Token)
                : hook.BeforeSignOutAsync(accountId, timeout.Token);
            await work.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("El trabajo previo al cierre de sesión superó el tiempo máximo; se cierra igualmente.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falló el trabajo previo al cierre de sesión; se cierra igualmente.");
        }
    }

    private async Task<AccountResult> CommitAsync(AuthResponse response)
    {
        await RunSignOutHookAsync(response.AccountId).ConfigureAwait(false);
        var session = AccountSession.From(response);
        AccountSession? previous;
        bool saved;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Si el almacén no se pudo leer, previous es null: la sesión anterior (si la hay) se sustituye sin revocarla.
            previous = await LoadSessionLockedAsync().ConfigureAwait(false);
            session = KeepEmailConfirmation(session, previous);
            saved = await store.SaveAsync(session).ConfigureAwait(false);
            if (saved)
            {
                Volatile.Write(ref _session, session);
                Volatile.Write(ref _loaded, true);
                store.SetLastLinkedAccountId(session.AccountId);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (!saved)
        {
            RevokeInBackground(session.RefreshToken);
            return AccountResult.Failure(AccountResultStatus.StorageFailed);
        }
        if (previous?.AccountId != session.AccountId) RaiseAccountChanged(AccountChangeReason.SignedIn);
        // La sesión remota anterior de este dispositivo ya no se usará.
        if (previous is not null && previous.RefreshToken != session.RefreshToken)
            RevokeInBackground(previous.RefreshToken);
        return AccountResult.Success(session.ToInfo());
    }

    private async Task<AccountSessionLoadResult> GetSessionAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _loaded)) return FromMemory(Volatile.Read(ref _session));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Requiere <see cref="_gate"/>. Lee el almacén hasta que una lectura responde (con o sin sesión) y lo memoriza;
    /// un fallo de lectura no se memoriza: devuelve <see cref="AccountSessionLoadStatus.ReadFailed"/> y la siguiente
    /// llamada vuelve a leer.
    /// </summary>
    private async Task<AccountSessionLoadResult> LoadLockedAsync()
    {
        if (!_loaded)
        {
            var result = await store.LoadAsync().ConfigureAwait(false);
            if (result.Status == AccountSessionLoadStatus.ReadFailed) return AccountSessionLoadResult.ReadFailed;
            Volatile.Write(ref _session, result.Status == AccountSessionLoadStatus.Loaded ? result.Session : null);
            Volatile.Write(ref _loaded, true);
        }
        return FromMemory(_session);
    }

    /// <summary>Requiere <see cref="_gate"/>. Sesión vigente o null (sin sesión o almacén ilegible).</summary>
    private async Task<AccountSession?> LoadSessionLockedAsync() =>
        (await LoadLockedAsync().ConfigureAwait(false)).Session;

    private static AccountSessionLoadResult FromMemory(AccountSession? session) =>
        session is null ? AccountSessionLoadResult.NoSession : AccountSessionLoadResult.Loaded(session);

    /// <summary>Requiere <see cref="_gate"/>.</summary>
    private async Task ClearLockedAsync()
    {
        Volatile.Write(ref _session, null);
        Volatile.Write(ref _loaded, true);
        await store.ClearAsync().ConfigureAwait(false);
    }

    private Task<bool> ClearIfCurrentAsync(AccountSession session) => ClearIfCurrentAsync(s => IsSameSession(s, session));

    /// <summary>Borra la sesión solo si la vigente cumple <paramref name="isSame"/> (no borra una sesión posterior).</summary>
    private async Task<bool> ClearIfCurrentAsync(Func<AccountSession, bool> isSame)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = await LoadSessionLockedAsync().ConfigureAwait(false);
            if (current is null || !isSame(current)) return false;
            await ClearLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        RaiseAccountChanged(AccountChangeReason.SessionExpired);
        return true;
    }

    private static bool IsSameSession(AccountSession? current, AccountSession expected) =>
        current is not null && current.AccountId == expected.AccountId && current.RefreshToken == expected.RefreshToken;

    private bool NeedsRefresh(AccountSession session, string? rejectedToken) =>
        rejectedToken is not null
            ? session.AccessToken == rejectedToken
            : session.AccessTokenExpiresAtUtc - RefreshMargin <= time.GetUtcNow();

    private void DiscardPending()
    {
        if (Interlocked.Exchange(ref _pending, null) is { } pending) RevokeInBackground(pending.Response.RefreshToken);
    }

    /// <summary>Revocación remota de mejor esfuerzo en segundo plano: quien la inicia no la espera.</summary>
    private void RevokeInBackground(string refreshToken) => RunInBackground(() => RevokeQuietlyAsync(refreshToken));

    /// <summary>Ejecuta fuera del contexto del llamador y registra la tarea hasta que termina (nunca queda sin observar).</summary>
    private Task<T> RunInBackground<T>(Func<Task<T>> work)
    {
        var task = Task.Run(work);
        lock (_backgroundLock) _background.Add(task);
        _ = task.ContinueWith(static (completed, state) => ((AccountService)state!).Untrack(completed), this,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private void Untrack(Task task)
    {
        lock (_backgroundLock) _background.Remove(task);
    }

    /// <summary>No lanza: cualquier fallo solo se registra. Sin token del llamador; la acota el timeout de Conexion.</summary>
    private async Task<bool> RevokeQuietlyAsync(string refreshToken)
    {
        try
        {
            await api.LogoutAsync(refreshToken, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("No se pudo revocar la sesión remota ({Kind}); caducará en el servidor.", ex.Kind);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fallo inesperado al revocar la sesión remota; caducará en el servidor.");
        }
        return false;
    }

    private AccountResult FromApiError(ApiException ex)
    {
        var result = ex.Kind switch
        {
            ApiErrorKind.NoNetwork => AccountResult.Failure(AccountResultStatus.NoNetwork),
            ApiErrorKind.ServerNotConfigured => AccountResult.Failure(AccountResultStatus.ServerNotConfigured),
            ApiErrorKind.TooManyRequests => new AccountResult { Status = AccountResultStatus.TooManyRequests, RetryAfter = ex.RetryAfter },
            ApiErrorKind.Validation when ex.Code == ApiErrorCodes.InvalidPassword => AccountResult.Failure(AccountResultStatus.InvalidPassword),
            ApiErrorKind.Validation when ex.Code == ApiErrorCodes.InvalidCode => AccountResult.Failure(AccountResultStatus.InvalidCode),
            ApiErrorKind.Validation => new AccountResult
            {
                Status = AccountResultStatus.ValidationFailed, FieldErrors = NormalizeFieldErrors(ex.FieldErrors)
            },
            ApiErrorKind.Conflict when ex.Code == ApiErrorCodes.EmailTaken => AccountResult.Failure(AccountResultStatus.EmailTaken),
            _ when ex.IsRejectedWith(ApiErrorCodes.LockedOut) => AccountResult.Failure(AccountResultStatus.LockedOut),
            // Por si el borrado de cuenta usa 423 (el contrato lo admite); se decide por el code, no solo por el estado.
            _ when ex.StatusCode == 423 && ex.Code == ApiErrorCodes.LockedOut => AccountResult.Failure(AccountResultStatus.LockedOut),
            _ when ex.IsRejectedWith(ApiErrorCodes.InvalidCredentials) => AccountResult.Failure(AccountResultStatus.InvalidCredentials),
            // Un 401/403 sin el code esperado (p. ej. la plataforma con el servidor parado) no es un rechazo de la API.
            _ => AccountResult.Failure(AccountResultStatus.ServerUnavailable)
        };
        logger.LogInformation("Operación de cuenta fallida: {Kind} ({Status}, code {Code}) → {Result}.",
            ex.Kind, ex.StatusCode, ex.Code, result.Status);
        return result;
    }

    private static readonly string[] KnownFields =
    [
        AccountFields.Email, AccountFields.Password, AccountFields.DisplayName, AccountFields.Code, AccountFields.NewPassword
    ];

    /// <summary>Lleva las claves del servidor («Email», «$.email», «request.NewPassword»…) a <see cref="AccountFields"/>.</summary>
    private static Dictionary<string, IReadOnlyList<string>> NormalizeFieldErrors(IReadOnlyDictionary<string, string[]> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, messages) in errors)
        {
            var name = key[(key.LastIndexOf('.') + 1)..];
            var field = KnownFields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)) ?? key;
            result[field] = result.TryGetValue(field, out var existing) ? (string[])[.. existing, .. messages] : messages;
        }
        return result;
    }

    /// <summary>Contraseña escrita para entrar o confirmar: solo se comprueba que exista y no supere el máximo.</summary>
    private static string? ValidateEnteredPassword(string? password) =>
        string.IsNullOrEmpty(password) ? AppResources.Account_PasswordRequired
        : password.Length > AccountRules.PasswordMaxLength
            ? string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_PasswordTooLong, AccountRules.PasswordMaxLength)
        : null;

    private static void AddError(Dictionary<string, IReadOnlyList<string>> errors, string field, string? message)
    {
        if (message is not null) errors[field] = new[] { message };
    }

    private static AccountResult Invalid(Dictionary<string, IReadOnlyList<string>> errors) =>
        new() { Status = AccountResultStatus.ValidationFailed, FieldErrors = errors };
}
