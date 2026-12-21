using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// La persona de este dispositivo en la cabecera (avatar de 44 en móvil) y en la tarjeta del pie del menú lateral
/// (escritorio): nombre, semilla del color y el comando que abre <b>Tú</b> (docs/design-system.md §5). Es compartido
/// (Singleton): lo exponen los ViewModels de las secciones y <see cref="AppShellViewModel"/>, que lo refresca en cada
/// navegación. Solo lee la cuenta y el alias locales (sin red).
/// </summary>
public sealed class UserAvatarModel : ObservableObject
{
    /// <summary>Semilla del color sin cuenta: estable en el dispositivo.</summary>
    public const string LocalSeed = "local";

    private readonly IAccountService _accounts;
    private readonly INavigationService _navigation;
    private readonly ILogger<UserAvatarModel> _logger;
    private readonly DBManager? _db;
    private string? _accountName;
    private string? _alias;
    private string _seed = LocalSeed;

    /// <param name="db">Alias local (sin cuenta). Opcional en los tests.</param>
    public UserAvatarModel(IAccountService accounts, INavigationService navigation, ILogger<UserAvatarModel> logger,
        DBManager? db = null)
    {
        _db = db;
        _accounts = accounts;
        _navigation = navigation;
        _logger = logger;
        OpenProfileCommand = new AsyncRelayCommand(OpenProfileAsync, OnNavigationErrorAsync);
    }

    /// <summary>Nombre de la cuenta; sin cuenta, el alias local; si no hay ninguno, «Tú».</summary>
    public string Name => !string.IsNullOrWhiteSpace(_accountName) ? _accountName
        : !string.IsNullOrWhiteSpace(_alias) ? _alias : AppResources.Avatar_Me;
    public string Seed { get => _seed; private set => SetProperty(ref _seed, value); }
    public bool IsSignedIn => !string.IsNullOrWhiteSpace(_accountName);
    /// <summary>«Tú: perfil y ajustes» o «Lucía: perfil y ajustes», para el avatar y la tarjeta del menú.</summary>
    public string Description => string.Format(System.Globalization.CultureInfo.CurrentCulture, AppResources.Avatar_OpenProfileDescription, Name);
    public AsyncRelayCommand OpenProfileCommand { get; }

    /// <summary>Vuelve a leer la cuenta local (memorizada por el servicio). Nunca lanza.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var account = await _accounts.GetCurrentAsync();
            var alias = _db is null ? null : (await _db.GetLocalProfileAsync()).Alias;
            SetAccount(account?.DisplayName, (account is null ? null : AvatarView.SeedFor(account.AccountId)), alias);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer la cuenta para el avatar.");
        }
    }

    private void SetAccount(string? name, string? id, string? alias)
    {
        var changed = !string.Equals(_accountName, name, StringComparison.Ordinal) || !string.Equals(_alias, alias, StringComparison.Ordinal);
        _accountName = name;
        _alias = alias;
        Seed = string.IsNullOrEmpty(id) ? LocalSeed : id;
        if (!changed) return;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(Description));
    }

    // Tú ya está en la pila (p. ej. Tú → Cuenta y se toca la tarjeta del menú de escritorio): no se apila otra vez.
    private Task OpenProfileAsync() => _navigation.IsOpen(ProfileViewModel.Route)
        ? Task.CompletedTask
        : _navigation.GoToAsync(ProfileViewModel.Route);

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo abrir Tú.");
        return Task.CompletedTask;
    }
}
