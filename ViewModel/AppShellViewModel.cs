using Microsoft.Extensions.Logging;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>AppShell</c>: la tarjeta de la persona al pie del menú lateral de escritorio (se refresca en cada
/// navegación, así que el nombre cambia al volver de Cuenta) y el destino de las secciones del menú.
/// </summary>
public sealed class AppShellViewModel(UserAvatarModel currentUser, INavigationService navigation, ILogger<AppShellViewModel> logger)
{
    public UserAvatarModel CurrentUser { get; } = currentUser;

    public Task RefreshAsync() => CurrentUser.RefreshAsync();

    /// <summary>Abre <paramref name="route"/> en lugar de la navegación del menú que se canceló. No lanza.</summary>
    public async Task OpenSectionAsync(string route)
    {
        try
        {
            await navigation.GoToAsync(route);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo abrir {Route} desde el menú.", route);
        }
    }
}
