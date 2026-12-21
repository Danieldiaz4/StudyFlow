namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>AppShell</c>: la tarjeta de la persona al pie del menú lateral de escritorio. Se refresca en cada
/// navegación, así que el nombre cambia al volver de Cuenta.
/// </summary>
public sealed class AppShellViewModel(UserAvatarModel currentUser)
{
    public UserAvatarModel CurrentUser { get; } = currentUser;

    public Task RefreshAsync() => CurrentUser.RefreshAsync();
}
