namespace StudyFlow.Services;

/// <summary>Navegación centralizada para que los ViewModels no dependan de <c>Shell</c>.</summary>
public interface INavigationService
{
    /// <summary>
    /// Hay una página de detalle a la que volver con <c>".."</c> y ninguna página modal encima. Por defecto
    /// <see langword="false"/> (los dobles de prueba).
    /// </summary>
    bool CanGoBack => false;

    /// <summary>
    /// La página de <paramref name="route"/> está abierta en la pila actual (es un segmento de la ubicación). Por defecto
    /// <see langword="false"/> (los dobles de prueba).
    /// </summary>
    bool IsOpen(string route) => false;

    /// <summary>
    /// Navega con parámetros que Shell conserva en la página: puede volver a aplicarlos (<c>ApplyQueryAttributes</c>) al
    /// regresar más tarde a ella. Para avisos que deben verse una sola vez, usa la sobrecarga de un solo uso.
    /// </summary>
    Task GoToAsync(string route, IDictionary<string, object>? parameters = null);

    /// <summary>
    /// Navega con parámetros de un solo uso (<see cref="ShellNavigationQueryParameters"/>): Shell los entrega una vez y no
    /// los vuelve a aplicar al regresar a la página. Por defecto delega en la otra sobrecarga (los dobles de prueba).
    /// </summary>
    Task GoToAsync(string route, ShellNavigationQueryParameters parameters) =>
        GoToAsync(route, (IDictionary<string, object>)parameters);
}

/// <summary>Navegación con Shell. Traduce los alias de transición de <see cref="AppRoutes"/> (<c>//inicio</c>).</summary>
public sealed class ShellNavigationService : INavigationService
{
    public bool CanGoBack =>
        Shell.Current is { } shell && shell.Navigation.NavigationStack.Count > 1 && shell.Navigation.ModalStack.Count == 0;

    public bool IsOpen(string route)
    {
        var location = Shell.Current?.CurrentState?.Location?.OriginalString;
        if (string.IsNullOrEmpty(location)) return false;
        var path = location.Split('?')[0].TrimEnd('/');
        return path.Split('/').Contains(route, StringComparer.Ordinal);
    }

    public Task GoToAsync(string route, IDictionary<string, object>? parameters = null)
    {
        var shell = CurrentShell();
        route = AppRoutes.Normalize(route);
        return parameters is null ? shell.GoToAsync(route) : shell.GoToAsync(route, parameters);
    }

    public Task GoToAsync(string route, ShellNavigationQueryParameters parameters) =>
        CurrentShell().GoToAsync(AppRoutes.Normalize(route), parameters);

    private static Shell CurrentShell() =>
        Shell.Current ?? throw new InvalidOperationException("La navegación requiere un Shell activo.");
}
