using StudyFlow.Data;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>
/// Sustituye a <see cref="IAuthenticatedApiCaller"/> en los ViewModels: la cuenta vigente se fija a mano y
/// <see cref="SwitchTo"/> simula un cambio de cuenta (o cierre de sesión) avisando como el servicio real.
/// </summary>
public sealed class FakeApiCallerForViewModel : IAuthenticatedApiCaller
{
    private event EventHandler? AccountChangedHandlers;

    public Guid? CurrentAccountId { get; set; }

    /// <summary>Número de suscriptores a <see cref="AccountChanged"/>: comprueba que la pantalla se desuscribe.</summary>
    public int SubscriberCount => AccountChangedHandlers?.GetInvocationList().Length ?? 0;

    public event EventHandler? AccountChanged
    {
        add => AccountChangedHandlers += value;
        remove => AccountChangedHandlers -= value;
    }

    /// <summary>Cambia la cuenta vigente (null = sesión cerrada) y lanza <see cref="AccountChanged"/>.</summary>
    public void SwitchTo(Guid? accountId)
    {
        CurrentAccountId = accountId;
        AccountChangedHandlers?.Invoke(this, EventArgs.Empty);
    }

    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Las pruebas de amistades no llaman a la API a través de este fake.");

    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Guid expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Las pruebas de amistades no llaman a la API a través de este fake.");
}
