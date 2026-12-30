using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>ProfilePage</c> (<b>Tú</b>, docs/design-system.md §5 y §11): avatar, alias local, vitrina y logros y,
/// debajo, las filas de Ajustes (Cuenta, Privacidad con sesión, Recordatorios, Sonido, Aspecto y Tus datos).
/// </summary>
public sealed class ProfileViewModel : BaseViewModel
{
    public const string Route = AppRoutes.Profile;
    public static string NoAccountSummary => AppResources.Profile_NoAccountSummary;
    public static string AccountUnknownSummary => AppResources.Profile_AccountUnknownSummary;
    // Compartir logros (etapa 3).
    public static string SharingUnknownNotice => AppResources.Profile_SharingUnknownNotice;
    public static string RetractTitle => AppResources.Profile_RetractTitle;
    public static string RetractAccept => AppResources.Profile_Retract;
    public static string ShareFailedTitle => AppResources.Profile_ShareFailedTitle;
    public static string RetractFailedTitle => AppResources.Profile_RetractFailedTitle;
    private static string AliasHelp => AppResources.Profile_AliasHelp;
    private const int MaxFeatured = 3;
    private const int MaxNearest = 2;
    private enum FeaturedChange { Add, Remove, MoveUp, MoveDown }
    private readonly IAchievementService _service;
    private readonly IDialogService _dialogs;
    private readonly IAccountService _accounts;
    private readonly INavigationService _navigation;
    private readonly ILogger<ProfileViewModel> _logger;
    private readonly ISharingService? _sharing;
    private readonly StudyReminderService? _reminders;
    private readonly ThemeService? _theme;
    private readonly SoundSettingsService? _soundSettings;
    private readonly SessionSoundService? _sounds;
    private string _alias = string.Empty;
    private string _accountSummary = NoAccountSummary;
    private string _remindersSummary = AppResources.Profile_RemindersNone;
    private string _remindersDescription = AppResources.Profile_RemindersNoneDescription;
    private bool _isSignedIn;
    private readonly TimeProvider _time;
    private bool _loaded;
    private int _generation = -1;
    private SynchronizationContext? _uiContext;
    private bool _isVisible;
    private MySharingState? _sharingState;
    private string? _sharingNotice;
    private CancellationTokenSource? _sharingCts;
    private Task _sharingTask = Task.CompletedTask;
    private Task _showcaseTask = Task.CompletedTask;

    /// <summary>Todo el catálogo. Cada logro conserva su objeto entre cargas: solo cambian sus datos.</summary>
    public ObservableCollection<AchievementItem> Items { get; } = [];
    public ObservableCollection<AchievementItem> Featured => FeaturedGroup.Items;
    /// <summary>Hasta tres logros elegidos, en grande.</summary>
    public AchievementGroup FeaturedGroup { get; }
    /// <summary>Los dos bloqueados más cerca de conseguirse, de familias distintas.</summary>
    public AchievementGroup NearestGroup { get; }
    /// <summary>Todos los logros, una fila por familia.</summary>
    public ObservableCollection<AchievementGroup> Families { get; } = [];
    /// <summary>Los creados por la persona: primero los pendientes y después los conseguidos, del más reciente al más antiguo.</summary>
    public AchievementGroup CustomGroup { get; }
    public bool ShowCustomEmpty => _loaded && !CustomGroup.HasItems;
    public bool CanCreateCustom => _loaded && !IsCustomLimitReached;
    public bool IsCustomLimitReached => CustomGroup.Items.Count(i => !i.IsUnlocked) >= CustomAchievement.MaxPending;
    public string CustomLimitMessage => CustomAchievementViewModel.LimitMessage;
    public bool HasAchievements => Items.Count > 0;
    /// <summary>«9 de 22».</summary>
    public string UnlockedSummary => FormatUnlocked(AppResources.Profile_ProgressOf);
    public string UnlockedDescription => FormatUnlocked(AppResources.Achievement_CountDescription);
    public string DisplayName => string.IsNullOrEmpty(_alias) ? AppResources.Profile_Title : _alias;
    /// <summary>Hay logros conseguidos y ninguno destacado: se dice cómo destacar uno. Sin ninguno conseguido, lo dice el estado vacío.</summary>
    public bool ShowFeaturedHint => _loaded && !FeaturedGroup.HasItems && !IsEmpty;
    public bool CanEdit => _loaded && !IsBusy;
    public override bool IsEmpty => _loaded && !Items.Any(x => x.IsUnlocked);
    public AsyncRelayCommand RetryCommand { get; }
    public AsyncRelayCommand EditAliasCommand { get; }
    public AsyncRelayCommand<AchievementItem> AddFeaturedCommand { get; }
    public AsyncRelayCommand<AchievementItem> RemoveFeaturedCommand { get; }
    public AsyncRelayCommand<AchievementItem> MoveUpCommand { get; }
    public AsyncRelayCommand<AchievementItem> MoveDownCommand { get; }
    public RelayCommand CloseDetailCommand { get; }
    public AsyncRelayCommand CreateCustomCommand { get; }
    public AsyncRelayCommand<CustomAchievementItem> EditCustomCommand { get; }
    /// <summary>Pide confirmación y borra el logro propio, pendiente o conseguido.</summary>
    public AsyncRelayCommand<CustomAchievementItem> DeleteCustomCommand { get; }
    /// <summary>Encola la publicación del logro (queda «Pendiente de enviar» hasta que el servidor la confirma).</summary>
    public AsyncRelayCommand<AchievementItem> ShareCommand { get; }
    /// <summary>Pide confirmación y encola la retirada del logro.</summary>
    public AsyncRelayCommand<AchievementItem> RetractCommand { get; }
    // Filas de Ajustes.
    public AsyncRelayCommand OpenAccountCommand { get; }
    /// <summary>Abre «Privacidad»; la fila solo se muestra con sesión (<see cref="IsSignedIn"/>).</summary>
    public AsyncRelayCommand OpenPrivacyCommand { get; }
    public AsyncRelayCommand OpenRemindersCommand { get; }
    /// <summary>Abre «Tus datos» (exportar, copia de seguridad y restaurar).</summary>
    public AsyncRelayCommand OpenBackupCommand { get; }
    // Aspecto: se guarda y se aplica al momento.
    public RelayCommand UseSystemThemeCommand { get; }
    public RelayCommand UseLightThemeCommand { get; }
    public RelayCommand UseDarkThemeCommand { get; }

    // Tono y volumen de los avisos de la sesión: se guardan al momento.
    public AsyncRelayCommand ChooseSoundCommand { get; }
    public AsyncRelayCommand TestSoundCommand { get; }
    public string SoundName => SoundLabel(CurrentSound);
    public string SoundDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_SoundDescription, SoundName);
    public bool HasSound => CurrentSound != AlertSound.None;
    /// <summary>De 0 a 100. Se guarda de 5 en 5 para no escribir en cada paso al arrastrar.</summary>
    public double Volume
    {
        get => _soundSettings?.Volume ?? SoundSettingsService.DefaultVolume;
        set
        {
            var rounded = (int)Math.Round(value / 5) * 5;
            if (_soundSettings is null || rounded == _soundSettings.Volume) return;
            _soundSettings.Volume = rounded;
            // Sin notificar Volume: movería el control mientras se arrastra o con las flechas del teclado.
            OnPropertyChanged(nameof(VolumeLabel));
        }
    }
    public string VolumeLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_VolumeValue, (int)Volume);
    private AlertSound CurrentSound => _soundSettings?.Sound ?? AlertSound.None;

    public bool IsSystemTheme => !IsLightTheme && !IsDarkTheme;
    public bool IsLightTheme => _theme?.Theme == AppTheme.Light;
    public bool IsDarkTheme => _theme?.Theme == AppTheme.Dark;

    /// <summary>La persona de este dispositivo (semilla del color del avatar). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }

    /// <summary>Semilla del color del avatar: la de la cuenta si la hay o, sin el modelo compartido, el alias.</summary>
    public string AvatarSeed => CurrentUser?.Seed ?? DisplayName;

    /// <summary>Nombre del avatar: el mismo que en las cabeceras y el menú (cuenta, alias o «Tú»).</summary>
    public string AvatarName => CurrentUser?.Name ?? DisplayName;

    /// <summary>Hay una cuenta con sesión en este dispositivo (lectura local): se ofrece la fila «Privacidad».</summary>
    public bool IsSignedIn
    {
        get => _isSignedIn;
        private set
        {
            if (!SetProperty(ref _isSignedIn, value)) return;
            OnPropertyChanged(nameof(ShowSocial));
            OpenPrivacyCommand.NotifyCanExecuteChanged();
            if (!value)
            {
                _sharingState = null;
                SharingNotice = null;
            }
            ApplySharingToItems();
        }
    }

    /// <summary>Funciones sociales de la etapa 3 (estado de compartir de cada logro): solo con sesión.</summary>
    public bool ShowSocial => IsSignedIn && _sharing is not null;

    /// <summary>Aviso cuando no se sabe qué está confirmado en el servidor (sin conexión, servidor caído…).</summary>
    public string? SharingNotice
    {
        get => _sharingNotice;
        private set { if (SetProperty(ref _sharingNotice, value)) OnPropertyChanged(nameof(HasSharingNotice)); }
    }

    public bool HasSharingNotice => !string.IsNullOrEmpty(SharingNotice);

    /// <summary>Fila «Cuenta»: «Sin cuenta · opcional» o el email vinculado (lectura local, sin red).</summary>
    public string AccountSummary
    {
        get => _accountSummary;
        private set { if (SetProperty(ref _accountSummary, value)) OnPropertyChanged(nameof(AccountDescription)); }
    }

    /// <summary>Lo mismo para lectores de pantalla, sin «·».</summary>
    public string AccountDescription => AccountSummary == NoAccountSummary
        ? AppResources.Profile_AccountDescriptionNoAccount
        : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_AccountDescription,
            AccountSummary == AccountUnknownSummary ? AccountUnknownSummary.ToLowerInvariant() : AccountSummary);

    /// <summary>Fila «Recordatorios»: «Sin recordatorios», «Desactivados» o «2 activos · próximo mañana a las 08:00».</summary>
    public string RemindersSummary { get => _remindersSummary; private set => SetProperty(ref _remindersSummary, value); }
    /// <summary>Descripción accesible de la fila, sin el separador «·».</summary>
    public string RemindersDescription { get => _remindersDescription; private set => SetProperty(ref _remindersDescription, value); }

    /// <param name="time">Reloj y zona horaria de las fechas de reconocimiento; por defecto, los del sistema.</param>
    /// <param name="sharing">Compartir logros (etapa 3). Sin él (null) no se muestra nada social.</param>
    /// <param name="reminders">Resumen de la fila «Recordatorios». Sin él (null) la fila muestra «Sin recordatorios».</param>
    /// <param name="currentUser">La persona de este dispositivo, para el color del avatar.</param>
    /// <param name="theme">Aspecto elegido. Sin él (null) se muestra «Sistema» y elegir no hace nada.</param>
    /// <param name="soundSettings">Tono y volumen elegidos. Sin él (null) se muestra «Sin sonido».</param>
    /// <param name="sounds">Reproduce el tono con «Probar».</param>
    public ProfileViewModel(IAchievementService service, IDialogService dialogs, IAccountService accounts,
        INavigationService navigation, ILogger<ProfileViewModel> logger, TimeProvider? time = null,
        ISharingService? sharing = null, StudyReminderService? reminders = null, UserAvatarModel? currentUser = null,
        ThemeService? theme = null, SoundSettingsService? soundSettings = null, SessionSoundService? sounds = null)
    {
        _service = service;
        _dialogs = dialogs;
        _accounts = accounts;
        _navigation = navigation;
        _logger = logger;
        _sharing = sharing;
        _reminders = reminders;
        CurrentUser = currentUser;
        _theme = theme;
        _soundSettings = soundSettings;
        _sounds = sounds;
        ChooseSoundCommand = new(ChooseSoundAsync, OnErrorAsync);
        TestSoundCommand = new(() => _sounds?.PlayAsync() ?? Task.CompletedTask, OnErrorAsync, () => HasSound);
        _time = time ?? TimeProvider.System;
        FeaturedGroup = new(AchievementRow.Featured, string.Empty, [], SelectAchievement);
        NearestGroup = new(AchievementRow.Nearest, AppResources.Achievement_NearestTitle, [], SelectAchievement);
        CustomGroup = new(AchievementRow.Custom, AppResources.CustomAchievement_SectionTitle, [], SelectAchievement);
        CloseDetailCommand = new(CloseDetail);
        CreateCustomCommand = new(() => _navigation.GoToAsync(CustomAchievementViewModel.Route), OnNavigationErrorAsync);
        EditCustomCommand = new(EditCustomAsync, OnNavigationErrorAsync);
        DeleteCustomCommand = new(DeleteCustomAsync, OnErrorAsync);
        OpenAccountCommand = new(() => _navigation.GoToAsync(AccountViewModel.Route), OnNavigationErrorAsync);
        OpenPrivacyCommand = new(() => _navigation.GoToAsync(PrivacyViewModel.Route), OnNavigationErrorAsync, () => IsSignedIn);
        OpenRemindersCommand = new(() => _navigation.GoToAsync(RemindersViewModel.Route), OnNavigationErrorAsync);
        OpenBackupCommand = new(() => _navigation.GoToAsync(BackupViewModel.Route), OnNavigationErrorAsync);
        UseSystemThemeCommand = new(() => SelectTheme(AppTheme.Unspecified));
        UseLightThemeCommand = new(() => SelectTheme(AppTheme.Light));
        UseDarkThemeCommand = new(() => SelectTheme(AppTheme.Dark));
        ShareCommand = new(ShareAsync, OnSharingErrorAsync);
        RetractCommand = new(RetractAsync, OnSharingErrorAsync);
        RetryCommand = new(InitializeAsync, OnErrorAsync, () => !IsBusy);
        EditAliasCommand = new(EditAliasAsync, OnErrorAsync, () => CanEdit);
        AddFeaturedCommand = new(item => ChangeFeaturedAsync(item, FeaturedChange.Add), OnErrorAsync);
        RemoveFeaturedCommand = new(item => ChangeFeaturedAsync(item, FeaturedChange.Remove), OnErrorAsync);
        MoveUpCommand = new(item => ChangeFeaturedAsync(item, FeaturedChange.MoveUp), OnErrorAsync);
        MoveDownCommand = new(item => ChangeFeaturedAsync(item, FeaturedChange.MoveDown), OnErrorAsync);
    }

    /// <summary>
    /// Carga el perfil y, en paralelo, el estado local de la cuenta y el resumen de los recordatorios (se refrescan al
    /// volver a la página). Con sesión, después pide el estado de compartir de cada logro y escucha
    /// <see cref="ISharingService.SharingStateChanged"/> hasta <see cref="Suspend"/>.
    /// </summary>
    public async Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        if (_sharing is not null)
        {
            _sharing.SharingStateChanged -= OnSharingStateChanged;
            _sharing.SharingStateChanged += OnSharingStateChanged;
        }
        var account = RefreshAccountAsync();
        var reminders = LoadRemindersSummaryAsync();
        await LoadProfileAsync();
        await Task.WhenAll(account, reminders, CurrentUser?.RefreshAsync() ?? Task.CompletedTask);
        OnPropertyChanged(nameof(AvatarSeed));
        OnPropertyChanged(nameof(AvatarName));
        await RefreshSharingStateAsync();
    }

    /// <summary>Al salir de la página: deja de escuchar los cambios de compartir y cancela las consultas en curso.</summary>
    public void Suspend()
    {
        _isVisible = false;
        if (_sharing is not null) _sharing.SharingStateChanged -= OnSharingStateChanged;
        _sharingCts?.Cancel();
    }

    private async Task ChooseSoundAsync()
    {
        if (_soundSettings is null) return;
        var sounds = Enum.GetValues<AlertSound>();
        var choice = await _dialogs.ChooseAsync(AppResources.Profile_SoundTitle, AppResources.Common_Cancel, null, [.. sounds.Select(SoundLabel)]);
        if (choice is null) return;
        _soundSettings.Sound = sounds.First(sound => SoundLabel(sound) == choice);
        OnPropertyChanged(nameof(SoundName));
        OnPropertyChanged(nameof(SoundDescription));
        OnPropertyChanged(nameof(HasSound));
        TestSoundCommand.NotifyCanExecuteChanged();
    }

    private static string SoundLabel(AlertSound sound) => sound switch
    {
        AlertSound.Bell => AppResources.Profile_SoundBell,
        AlertSound.Bowl => AppResources.Profile_SoundBowl,
        AlertSound.Marimba => AppResources.Profile_SoundMarimba,
        AlertSound.Harp => AppResources.Profile_SoundHarp,
        _ => AppResources.Profile_SoundNone
    };

    private void SelectTheme(AppTheme theme)
    {
        _theme?.Save(theme);
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    /// <summary>Lee los recordatorios para la fila de Ajustes. Nunca lanza: si falla, la fila invita a abrirlos.</summary>
    private async Task LoadRemindersSummaryAsync()
    {
        if (_reminders is null) return;
        try
        {
            var reminders = await _reminders.GetRemindersAsync();
            (RemindersSummary, RemindersDescription) = DescribeReminders(reminders, _reminders.GetLocalNow());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudieron leer los recordatorios.");
            RemindersSummary = AppResources.Profile_RemindersTapToSee;
            RemindersDescription = AppResources.Reminders_Title;
        }
    }

    /// <summary>Texto de la fila y su versión para lectores de pantalla.</summary>
    internal static (string Summary, string Description) DescribeReminders(IReadOnlyList<StudyReminder> reminders, DateTimeOffset nowLocal)
    {
        if (reminders.Count == 0) return (AppResources.Profile_RemindersNone, AppResources.Profile_RemindersNoneDescription);
        var active = reminders.Count(r => r.IsEnabled);
        if (active == 0) return (AppResources.Profile_RemindersOff, AppResources.Profile_RemindersOffDescription);

        var count = active == 1
            ? AppResources.Profile_RemindersActiveOne
            : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RemindersActiveOther, active);
        if (StudyReminderService.GetNextOccurrence(reminders, nowLocal) is not { } next)
            return (count, string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RemindersCountDescription, count));
        var when = StudyReminderService.FormatNext(next, nowLocal);
        return (string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RemindersNextSummary, count, when),
            string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RemindersNextDescription, count, when));
    }

    /// <summary>Espera a que termine el refresco lanzado por el último <see cref="ISharingService.SharingStateChanged"/> (para tests).</summary>
    internal Task WhenSharingStateHandledAsync() => _sharingTask;

    /// <summary>Espera a que termine la publicación de la vitrina lanzada en segundo plano (para tests).</summary>
    internal Task WhenShowcasePublishedAsync() => _showcaseTask;

    /// <summary>Puede llegar desde cualquier hilo: se pasa al contexto de la UI capturado en <see cref="InitializeAsync"/>.</summary>
    private void OnSharingStateChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleSharingStateChanged();
        else context.Post(static state => ((ProfileViewModel)state!).HandleSharingStateChanged(), this);
    }

    private void HandleSharingStateChanged()
    {
        if (!_isVisible) return;
        _sharingTask = RefreshAccountAndSharingAsync();
    }

    /// <summary>Un cambio de compartir puede deberse a un cambio de cuenta: se relee la cuenta local y luego el estado.</summary>
    private async Task RefreshAccountAndSharingAsync()
    {
        await RefreshAccountAsync();
        await RefreshSharingStateAsync();
    }

    /// <summary>
    /// Estado de compartir de cada logro (sin forzar: el servicio usa la memoria si ya consultó). Nunca lanza. Sin sesión
    /// o con la sesión caducada, oculta lo social.
    /// </summary>
    private async Task RefreshSharingStateAsync()
    {
        if (!ShowSocial)
        {
            ApplySharingToItems();
            return;
        }
        var cts = new CancellationTokenSource();
        var previous = _sharingCts;
        _sharingCts = cts;
        previous?.Cancel();
        try
        {
            var result = await _sharing!.GetMySharingStateAsync(cancellationToken: cts.Token);
            if (cts.IsCancellationRequested) return;
            switch (result.Status)
            {
                case SharingResultStatus.NotSignedIn:
                case SharingResultStatus.SessionExpired:
                    IsSignedIn = false;
                    return;
                case SharingResultStatus.AccountChanged:
                    // El servicio avisa con SharingStateChanged y se vuelve a consultar.
                    return;
            }
            if (result.Value is { } state) _sharingState = state;
            SharingNotice = result.IsSuccess && _sharingState is { IsServerStateKnown: true } ? null : SharingUnknownNotice;
            ApplySharingToItems();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Consulta del estado de compartir cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo consultar el estado de compartir.");
            SharingNotice = SharingUnknownNotice;
        }
        finally
        {
            if (ReferenceEquals(_sharingCts, cts)) _sharingCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Muestra en cada logro desbloqueado su estado de compartir (o nada sin sesión).</summary>
    private void ApplySharingToItems()
    {
        var show = ShowSocial;
        foreach (var item in Items)
            item.SetSharing(show, _sharingState?.StateOf(item.Id) ?? AchievementShareState.NotShared);
    }

    private async Task ShareAsync(AchievementItem? item)
    {
        if (item is not { CanShare: true } || !ShowSocial) return;
        var result = await _sharing!.ShareAchievementAsync(item.Id);
        await ApplyShareResultAsync(item, result, AchievementShareState.Pending, ShareFailedTitle);
    }

    private async Task RetractAsync(AchievementItem? item)
    {
        if (item is not { CanRetract: true } || !ShowSocial) return;
        if (!await _dialogs.ConfirmAsync(RetractTitle, BuildRetractMessage(item), RetractAccept)) return;
        // Con el diálogo abierto pudo cerrarse la sesión o cambiar el estado.
        if (!item.CanRetract || !ShowSocial) return;
        var result = await _sharing!.RetractAchievementAsync(item.Id);
        await ApplyShareResultAsync(item, result, AchievementShareState.NotShared, RetractFailedTitle);
    }

    /// <summary>«Primer paso dejará de verse en la actividad y en tu perfil…».</summary>
    internal static string BuildRetractMessage(AchievementItem item) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RetractMessage, item.Name);

    /// <summary>Con éxito, el estado cambia al momento y luego se confirma con el del servicio; si falla, se avisa.</summary>
    private async Task ApplyShareResultAsync(AchievementItem item, SharingResult result, AchievementShareState expected, string failureTitle)
    {
        if (result.IsSuccess)
        {
            item.SetSharing(ShowSocial, expected);
            await RefreshSharingStateAsync();
            return;
        }
        if (result.Status is SharingResultStatus.NotSignedIn or SharingResultStatus.SessionExpired) IsSignedIn = false;
        await _dialogs.ShowAlertAsync(failureTitle, SharingMessages.DescribeFailure(result));
    }

    /// <summary>Publica la vitrina (solo los logros compartidos, lo filtra el servicio) sin bloquear la pantalla.</summary>
    private void PublishShowcaseInBackground(IReadOnlyList<string> ids)
    {
        if (!ShowSocial) return;
        _showcaseTask = PublishShowcaseAsync(ids);
    }

    private async Task PublishShowcaseAsync(IReadOnlyList<string> ids)
    {
        try
        {
            var result = await _sharing!.PublishShowcaseAsync(ids).ConfigureAwait(false);
            if (!result.IsSuccess) _logger.LogInformation("No se pudo publicar la vitrina: {Status}.", result.Status);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo publicar la vitrina.");
        }
    }

    private Task OnSharingErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado al compartir o retirar un logro.");
        return _dialogs.ShowAlertAsync(ShareFailedTitle, CommonMessages.UnexpectedErrorMessage);
    }

    /// <summary>Un fallo al leer la cuenta no impide ver el perfil: solo cambia el texto de la fila.</summary>
    private async Task RefreshAccountAsync()
    {
        try
        {
            var account = await _accounts.GetCurrentAsync();
            AccountSummary = account is null ? NoAccountSummary : account.Email;
            IsSignedIn = account is not null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer el estado local de la cuenta.");
            AccountSummary = AccountUnknownSummary;
            IsSignedIn = false;
        }
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir una pantalla de ajustes desde Tú.");
        ErrorMessage = AppResources.Profile_NavigationFailed;
        return Task.CompletedTask;
    }

    private async Task LoadProfileAsync()
    {
        if (IsBusy) return;
        ClearStaleProfile();
        SetBusy(true);
        ErrorMessage = null;
        try { await LoadAsync(); }
        catch (Exception ex) { await OnErrorAsync(ex); }
        finally { SetBusy(false); }
    }

    private async Task LoadAsync()
    {
        var profile = await _service.GetProfileAsync();
        if (profile.Evaluation.Generation != _service.DataGeneration)
            throw new InvalidOperationException("Los datos han cambiado. Vuelve a intentarlo.");
        _generation = profile.Evaluation.Generation;
        _alias = profile.Alias;
        // Solo los destacados que siguen en el catálogo: su posición decide si se pueden subir o bajar.
        var featuredIds = profile.FeaturedIds
            .Where(id => profile.Evaluation.Progress.Any(p => p.Definition.Id == id)).ToList();
        for (var i = 0; i < profile.Evaluation.Progress.Count; i++)
        {
            var progress = profile.Evaluation.Progress[i];
            if (Items.Count == i) Items.Add(new AchievementItem(progress, featured: false, _time));
            var position = featuredIds.IndexOf(progress.Definition.Id);
            Items[i].Update(progress, position, featuredIds.Count, MaxFeatured);
        }
        if (Families.Count == 0)
            foreach (var family in Items.GroupBy(i => FamilyName(i.Symbol)).OrderBy(g => g.Min(i => i.Symbol)))
                Families.Add(new(AchievementRow.Family, family.Key, family, SelectAchievement));
        FeaturedGroup.Replace(featuredIds.Select(id => Items.First(x => x.Id == id)).ToArray());
        NearestGroup.Replace(NearestOf(Items));
        UpdateCustom(profile.Evaluation.Custom);
        // Un logro que sale de su fila (se quita de destacados, se consigue, se borra) se lleva su detalle.
        if (new[] { FeaturedGroup, NearestGroup, CustomGroup }.Any(g => g.Detail.Any(i => !g.Items.Contains(i)))) CloseDetail();
        _loaded = true;
        ApplySharingToItems();
        NotifyProfile();
    }

    /// <summary>Como en el catálogo, cada logro conserva su objeto entre cargas.</summary>
    private void UpdateCustom(IReadOnlyList<CustomAchievementProgress> custom)
    {
        var current = CustomGroup.Items.OfType<CustomAchievementItem>().ToDictionary(i => i.Id, StringComparer.Ordinal);
        var items = new List<AchievementItem>(custom.Count);
        foreach (var progress in custom.OrderByDescending(c => c.Achievement.UnlockedAtUtc ?? DateTime.MaxValue))
        {
            if (current.TryGetValue(progress.Achievement.Id, out var item)) item.Update(progress);
            else item = new(progress, _time);
            items.Add(item);
        }
        CustomGroup.Replace(items);
    }

    private Task EditCustomAsync(CustomAchievementItem? item) => item is not { CanEdit: true } ? Task.CompletedTask
        : _navigation.GoToAsync(CustomAchievementViewModel.Route, new Dictionary<string, object> { [CustomAchievementViewModel.IdParameter] = item.Id });

    private async Task DeleteCustomAsync(CustomAchievementItem? item)
    {
        if (!CanEdit || item is null) return;
        ErrorMessage = null;
        if (!await _dialogs.ConfirmAsync(AppResources.CustomAchievement_DeleteTitle,
            string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_DeleteMessage, item.Name), AppResources.CustomAchievement_Delete)) return;
        SetBusy(true);
        try
        {
            await _service.DeleteCustomAsync(item.Id);
            await LoadAsync();
        }
        finally { SetBusy(false); }
    }

    /// <summary>
    /// El siguiente de cada familia, de más a menos avanzado. Volver tras una pausa no cuenta: no se avanza hacia ello.
    /// </summary>
    private static AchievementItem[] NearestOf(IEnumerable<AchievementItem> items) =>
        items.Where(i => !i.IsUnlocked && i.Symbol != AchievementSymbol.Return).DistinctBy(i => i.Symbol)
            .OrderByDescending(i => i.Progress).Take(MaxNearest).ToArray();

    private static string FamilyName(AchievementSymbol symbol) => symbol switch
    {
        AchievementSymbol.Hours => AppResources.Achievement_FamilyHours,
        AchievementSymbol.Sessions => AppResources.Achievement_FamilySessions,
        AchievementSymbol.Days => AppResources.Achievement_FamilyDays,
        AchievementSymbol.Streak => AppResources.Achievement_FamilyStreak,
        AchievementSymbol.Goal => AppResources.Achievement_FamilyGoals,
        _ => AppResources.Achievement_FamilyConsistency
    };

    private string FormatUnlocked(string format) =>
        string.Format(CultureInfo.CurrentCulture, format, Items.Count(i => i.IsUnlocked), Items.Count);

    /// <summary>Abre el detalle bajo la fila pulsada y cierra el que hubiera; pulsar el mismo lo cierra.</summary>
    private void SelectAchievement(AchievementGroup group, AchievementItem item)
    {
        var wasOpen = group.Detail.Contains(item);
        CloseDetail();
        if (wasOpen) return;
        item.SelectedIn = group.Row;
        group.Detail.Add(item);
    }

    private void CloseDetail()
    {
        foreach (var group in Families.Append(FeaturedGroup).Append(NearestGroup).Append(CustomGroup))
        {
            foreach (var item in group.Detail) item.SelectedIn = AchievementRow.None;
            if (group.Detail.Count > 0) group.Detail.Clear();
        }
    }

    private async Task EditAliasAsync()
    {
        if (!CanEdit) return;
        // El diálogo abierto no es una carga: IsBusy se reserva para guardar y recargar. La reentrada la impide
        // el propio comando (AsyncRelayCommand), que es el único que llama a este método.
        ErrorMessage = null;
        // Un alias rechazado no se pierde: el diálogo se reabre con lo escrito y el motivo.
        var draft = _alias;
        var message = AliasHelp;
        while (true)
        {
            var input = await _dialogs.PromptAsync(AppResources.Profile_AliasPromptTitle, message, draft);
            if (input is null) return;
            string alias;
            try
            {
                alias = LocalProfile.NormalizeAlias(input);
            }
            catch (ArgumentException ex)
            {
                draft = input;
                ErrorMessage = ex.Message;
                message = $"{ex.Message} {AliasHelp}";
                continue;
            }
            // Tampoco se pierde si el perfil cambió con el diálogo abierto: se reabre con lo escrito y el motivo.
            if (await GetAliasSaveBlockAsync() is { } blocked)
            {
                draft = input;
                ErrorMessage = blocked;
                message = $"{blocked} {AliasHelp}";
                continue;
            }
            await SaveAliasAsync(alias);
            return;
        }
    }

    /// <summary>
    /// Motivo por el que el alias no puede guardarse ahora, o <c>null</c> si puede. Mientras el diálogo estaba
    /// abierto pudo empezar otra carga o guardado (no se solapan) o restaurarse una copia (se recarga el perfil).
    /// </summary>
    private async Task<string?> GetAliasSaveBlockAsync()
    {
        if (IsBusy) return AppResources.Profile_UpdatingBlock;
        if (_generation == _service.DataGeneration) return null;
        SetBusy(true);
        try { await LoadAsync(); }
        finally { SetBusy(false); }
        return AppResources.Profile_DataChangedBlock;
    }

    private async Task SaveAliasAsync(string alias)
    {
        ErrorMessage = null;
        EnsureGeneration();
        SetBusy(true);
        try
        {
            await _service.SaveAliasAsync(alias, _generation);
            await LoadAsync();
            // El avatar compartido (cabeceras y menú) también usa el alias sin cuenta.
            if (CurrentUser is not null) await CurrentUser.RefreshAsync();
            OnPropertyChanged(nameof(AvatarName));
        }
        finally { SetBusy(false); }
    }

    private async Task ChangeFeaturedAsync(AchievementItem? item, FeaturedChange change)
    {
        if (!CanEdit || item is null) return;
        ErrorMessage = null;
        EnsureGeneration();
        var ids = Featured.Select(x => x.Id).ToList();
        // Un cambio sin efecto (subir el primero, bajar el último) no guarda ni muestra el indicador de carga.
        if (!TryApply(ids, item, change)) return;
        SetBusy(true);
        try
        {
            await _service.SetFeaturedAsync(ids, _generation);
            await LoadAsync();
        }
        finally { SetBusy(false); }
        // Guardada en local: con sesión se publica la vitrina en segundo plano (no se espera ni bloquea la pantalla).
        PublishShowcaseInBackground(ids);
    }

    /// <summary>Aplica el cambio a la lista de destacados; <c>false</c> si no hay nada que guardar.</summary>
    private bool TryApply(List<string> ids, AchievementItem item, FeaturedChange change)
    {
        var index = ids.IndexOf(item.Id);
        if (change == FeaturedChange.Add)
        {
            if (!item.IsUnlocked || index >= 0) return false;
            if (ids.Count == MaxFeatured)
            {
                ErrorMessage = AppResources.Profile_FeaturedLimit;
                return false;
            }
            ids.Add(item.Id);
            return true;
        }
        if (index < 0) return false;
        if (change == FeaturedChange.Remove)
        {
            ids.RemoveAt(index);
            return true;
        }
        var destination = index + (change == FeaturedChange.MoveUp ? -1 : 1);
        if (destination < 0 || destination >= ids.Count) return false;
        (ids[index], ids[destination]) = (ids[destination], ids[index]);
        return true;
    }

    private void EnsureGeneration()
    {
        if (_generation != _service.DataGeneration)
            throw new InvalidOperationException("Los datos han cambiado. Pulsa Reintentar para actualizar el perfil.");
    }

    private void SetBusy(bool value)
    {
        IsBusy = value;
        OnPropertyChanged(nameof(CanEdit));
        RetryCommand.NotifyCanExecuteChanged();
        EditAliasCommand.NotifyCanExecuteChanged();
    }

    private void NotifyProfile()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(AvatarSeed));
        OnPropertyChanged(nameof(AvatarName));
        OnPropertyChanged(nameof(HasAchievements));
        OnPropertyChanged(nameof(ShowFeaturedHint));
        OnPropertyChanged(nameof(UnlockedSummary));
        OnPropertyChanged(nameof(UnlockedDescription));
        OnPropertyChanged(nameof(ShowCustomEmpty));
        OnPropertyChanged(nameof(CanCreateCustom));
        OnPropertyChanged(nameof(IsCustomLimitReached));
        NotifyEmptyChanged();
    }

    private void ClearStaleProfile()
    {
        if (_generation == _service.DataGeneration) return;
        CloseDetail();
        Items.Clear();
        FeaturedGroup.Replace([]);
        NearestGroup.Replace([]);
        CustomGroup.Replace([]);
        Families.Clear();
        _alias = string.Empty;
        _loaded = false;
        NotifyProfile();
        OnPropertyChanged(nameof(CanEdit));
    }

    private Task OnErrorAsync(Exception ex)
    {
        ClearStaleProfile();
        _logger.LogWarning(ex, "No se pudo cargar o guardar el perfil local.");
        ErrorMessage = ex is ArgumentException ? ex.Message : AppResources.Profile_UpdateFailed;
        return Task.CompletedTask;
    }
}

/// <summary>Presentación del catálogo; los umbrales y desbloqueos proceden del servicio.</summary>
public class AchievementItem(AchievementProgress value, bool featured, TimeProvider? time = null) : ObservableObject
{
    private AchievementRow _selectedIn;
    private bool _isFeaturedFull;
    private bool _sharingVisible;
    private AchievementShareState _shareState;

    /// <summary>Estado de compartir (solo tiene sentido con <see cref="ShowSharing"/>).</summary>
    public AchievementShareState ShareState => _shareState;
    /// <summary>Con sesión y desbloqueado: se muestra el estado y la acción «Compartir» o «Retirar».</summary>
    public bool ShowSharing => _sharingVisible && IsUnlocked;
    public bool CanShare => ShowSharing && _shareState == AchievementShareState.NotShared;
    /// <summary>Compartido o pendiente de enviar: se puede retirar (sustituye la publicación pendiente).</summary>
    public bool CanRetract => ShowSharing && _shareState != AchievementShareState.NotShared;
    /// <summary>«Sin compartir», «Pendiente de enviar» o «Compartido con tus amigos».</summary>
    public string ShareStatus => SharingMessages.StateText(_shareState);
    /// <summary>Icono del estado (distinto en cada uno: no se distingue solo por color).</summary>
    public string ShareIcon => SharingMessages.StateIcon(_shareState);
    public string ShareStatusDescription => $"{Name}: {ShareStatus.ToLowerInvariant()}";
    public string ShareDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_ShareDescription, Name);
    public string RetractDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RetractDescription, Name);

    /// <summary>
    /// Datos de una carga nueva, sin recrear el objeto: ni las vistas ni el detalle abierto se pierden.
    /// </summary>
    /// <param name="position">Posición entre los destacados, o -1 si no lo es.</param>
    internal void Update(AchievementProgress progress, int position, int featuredCount, int maxFeatured)
    {
        value = progress;
        featured = position >= 0;
        CanMoveUp = position > 0;
        CanMoveDown = featured && position < featuredCount - 1;
        _isFeaturedFull = featuredCount >= maxFeatured;
        // Sin nombre: han cambiado todas.
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Actualiza lo social sin recrear la tarjeta (la lista no se recarga).</summary>
    internal void SetSharing(bool visible, AchievementShareState state)
    {
        if (_sharingVisible == visible && _shareState == state) return;
        _sharingVisible = visible;
        _shareState = state;
        OnPropertyChanged(nameof(ShareState));
        OnPropertyChanged(nameof(ShowSharing));
        OnPropertyChanged(nameof(CanShare));
        OnPropertyChanged(nameof(CanRetract));
        OnPropertyChanged(nameof(ShareStatus));
        OnPropertyChanged(nameof(ShareIcon));
        OnPropertyChanged(nameof(ShareStatusDescription));
    }

    // La misma zona que usa el evaluador de logros, no la del proceso.
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    public string Id => value.Definition.Id;
    public string Name => value.Definition.Name;
    public AchievementSymbol Symbol => value.Definition.Symbol;
    public int Level => value.Definition.Level;
    public string Condition => value.Definition.Description;
    public double Progress => value.Progress;
    public bool IsUnlocked => value.IsUnlocked;
    public bool CanFeature => IsUnlocked && !featured;
    public bool IsFeatured => featured;
    public bool ShowFeature => CanFeature && !_isFeaturedFull;
    /// <summary>Se podría destacar, pero ya hay tres.</summary>
    public bool ShowFeatureLimit => CanFeature && _isFeaturedFull;
    /// <summary>Fila en la que tiene el detalle abierto.</summary>
    public AchievementRow SelectedIn { get => _selectedIn; internal set => SetProperty(ref _selectedIn, value); }
    /// <summary>Posición en la vitrina: el primero no se puede subir ni el último bajar.</summary>
    public bool CanMoveUp { get; private set; }
    public bool CanMoveDown { get; private set; }
    /// <summary>«11 de 25» o «3 h 25 min de 10 h».</summary>
    public string ProgressLabel => FormatProgress(StudyStatsService.FormatDuration);
    /// <summary>Lo mismo para lectores de pantalla: «3 horas y 25 minutos de 10 horas».</summary>
    public string SpokenProgress => FormatProgress(StudyStatsService.FormatSpokenDuration);
    /// <summary>«Conseguido el 3 de diciembre de 2026». Los históricos no tienen fecha: no se sabe cuándo se cumplieron.</summary>
    public string Recognition => value.Unlock is not { } unlock ? string.Empty
        : unlock.IsHistorical ? AppResources.Profile_RecognizedHistorical
        : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RecognizedOn,
            ToLocal(unlock).ToString(AppResources.Common_DateLongFormat, CultureInfo.CurrentCulture));
    /// <summary>Bajo un destacado: «3 dic», con el año si no es el actual.</summary>
    public string ShortRecognition => value.Unlock is not { } unlock ? string.Empty
        : unlock.IsHistorical ? AppResources.Profile_RecognizedHistorical
        : ToLocal(unlock) is var date && date.Year == _time.GetLocalNow().Year
            ? date.ToString(AppResources.Common_DateShortFormat, CultureInfo.CurrentCulture)
            : date.ToString(AppResources.Common_DateShortYearFormat, CultureInfo.CurrentCulture);
    /// <summary>Cifra bajo el símbolo en la fila de su familia, que ya dice de qué es: «50».</summary>
    public string Figure => value.Definition.Condition switch
    {
        AchievementCondition.Return => AppResources.Achievement_CaptionReturn,
        AchievementCondition.WeekDays => AppResources.Achievement_CaptionWeekDays,
        AchievementCondition.Seconds => (value.Definition.Target / 3600).ToString(CultureInfo.CurrentCulture),
        _ => value.Definition.Target.ToString(CultureInfo.CurrentCulture)
    };
    public string LevelLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Achievement_Level, Level, AchievementCatalog.MaxLevel);
    /// <summary>
    /// «Te faltan 4 días». La racha y la mejor semana no se completan sumando días sueltos, así que dicen hasta dónde se llegó.
    /// </summary>
    public string Remaining => FormatRemaining(StudyStatsService.FormatDuration);
    public string SpokenRemaining => FormatRemaining(StudyStatsService.FormatSpokenDuration);
    /// <summary>Volver tras una pausa se cumple o no: sin barra ni cuenta.</summary>
    public bool ShowProgress => !IsUnlocked && value.Definition.Condition != AchievementCondition.Return;
    /// <summary>«26 de 30. Te faltan 4 días.».</summary>
    public string DetailProgress => JoinProgress(ProgressLabel, Remaining);
    public string SpokenDetailProgress => JoinProgress(SpokenProgress, SpokenRemaining);
    /// <summary>
    /// Todo lo que se ve en el símbolo, para lectores de pantalla: «50 horas, conseguido el 3 de diciembre de 2026. Nivel 2
    /// de 3.» o «100 horas, bloqueado, te faltan 40 horas. Nivel 2 de 3.».
    /// </summary>
    public virtual string Description => IsUnlocked
        ? $"{Name}, {LowerFirst(Recognition)}. {LevelLabel}."
        : $"{Name}, {LowerFirst(AppResources.Profile_Locked)}, {LowerFirst(SpokenRemaining)}. {LevelLabel}.";
    public string CloseDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Achievement_CloseDetail, Name);
    public string FeatureDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_FeatureDescription, Name);
    public string RemoveDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_RemoveFeaturedDescription, Name);
    public string UpDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_MoveUpDescription, Name);
    public string DownDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Profile_MoveDownDescription, Name);

    private DateTime ToLocal(AchievementUnlock unlock) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(unlock.RecognizedAtUtc, DateTimeKind.Utc), _time.LocalTimeZone);

    private protected static string LowerFirst(string text) => text.Length == 0 ? text : char.ToLower(text[0], CultureInfo.CurrentCulture) + text[1..];

    // La primera meta ya dice hasta dónde llegó la mejor semana: su progreso sería repetirlo.
    private string JoinProgress(string progress, string remaining) =>
        value.Definition.Condition == AchievementCondition.WeeklyGoal ? $"{remaining}." : $"{progress}. {remaining}.";

    private string FormatRemaining(Func<int, string> duration)
    {
        if (IsUnlocked) return string.Empty;
        var culture = CultureInfo.CurrentCulture;
        string Count(double count, string one, string other) => count == 1 ? one : string.Format(culture, other, count);
        var left = Math.Max(1, value.Target - value.Current);
        switch (value.Definition.Condition)
        {
            case AchievementCondition.Seconds:
                var minutes = (int)Math.Ceiling(left / 60);
                return string.Format(culture, StudyStatsService.IsSingularDuration(minutes)
                    ? AppResources.Achievement_RemainingTime_One : AppResources.Achievement_RemainingTime_Other, duration(minutes));
            case AchievementCondition.Sessions:
                return Count(left, AppResources.Achievement_RemainingSessions_One, AppResources.Achievement_RemainingSessions_Other);
            case AchievementCondition.Streak when value.Current > 0:
                return Count(value.Current, AppResources.Achievement_BestStreak_One, AppResources.Achievement_BestStreak_Other);
            case AchievementCondition.WeekDays when value.Current > 0:
                return Count(value.Current, AppResources.Achievement_BestWeek_One, AppResources.Achievement_BestWeek_Other);
            case AchievementCondition.WeeklyGoal when value.Current > 0:
                // Sin llegar a cumplirla nunca se lee «100 %».
                return string.Format(culture, AppResources.Achievement_BestWeekGoal, Math.Min(0.99, value.Current).ToString("P0", culture));
            case AchievementCondition.WeeklyGoal or AchievementCondition.GoalWeeks:
                return Count(left, AppResources.Achievement_RemainingWeeks_One, AppResources.Achievement_RemainingWeeks_Other);
            case AchievementCondition.Return:
                return Condition;
            default:
                return Count(left, AppResources.Achievement_RemainingDays_One, AppResources.Achievement_RemainingDays_Other);
        }
    }

    private string FormatProgress(Func<int, string> duration)
    {
        var current = value.Current;
        // El tiempo va en horas y minutos; los minutos se truncan para no dar por alcanzado el umbral antes de tiempo.
        return value.Definition.Condition == AchievementCondition.Seconds
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Profile_ProgressOf,
                duration(WholeMinutes(current)), duration(WholeMinutes(value.Target)))
            : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_ProgressOf,
                current.ToString("0", CultureInfo.CurrentCulture), value.Target.ToString("0", CultureInfo.CurrentCulture));
    }

    private static int WholeMinutes(double seconds) => (int)Math.Min(int.MaxValue, Math.Floor(seconds / 60d));
}

/// <summary>Textos del banner de celebración que comparten Inicio y Sesión: primero los logros propios y después los del catálogo.</summary>
public static class AchievementCelebration
{
    /// <summary>Con más logros que este número, el resto se resume y se remite al perfil.</summary>
    public const int MaxListedNames = 3;

    /// <summary>Une el lote recién reclamado con el que aún no se ha cerrado; ver <see cref="CelebrationBatch.Merge"/>.</summary>
    public static CelebrationBatch? Merge(CelebrationBatch? pending, CelebrationBatch claimed, int generation) =>
        CelebrationBatch.Merge(pending, claimed, generation);

    /// <summary>«Has desbloqueado un logro» / «Has desbloqueado 3 logros».</summary>
    public static string Title(CelebrationBatch batch) => batch.Count == 1
        ? AppResources.Profile_CelebrationTitle_One
        : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_CelebrationTitle_Other, batch.Count);

    /// <summary>«Primer paso», «Primer paso y Constancia» o «A, B, C y 2 más. Consúltalos en tu perfil.».</summary>
    public static string Detail(CelebrationBatch batch)
    {
        var names = batch.Custom.Select(c => c.Name)
            .Concat(batch.AchievementIds.Select(id => AchievementCatalog.Find(id)?.Name).OfType<string>()).ToList();
        if (names.Count == 0) return AppResources.Profile_CelebrationSeeProfile;
        var rest = batch.Count - Math.Min(names.Count, MaxListedNames);
        if (rest > 0)
            return string.Format(CultureInfo.CurrentCulture, AppResources.Profile_CelebrationMore,
                string.Join(", ", names.Take(MaxListedNames)), rest);
        return names.Count == 1
            ? names[0]
            : string.Format(CultureInfo.CurrentCulture, AppResources.Profile_CelebrationPair,
                string.Join(", ", names.Take(names.Count - 1)), names[^1]);
    }

    /// <summary>Símbolos de los logros que nombra <see cref="Detail"/>.</summary>
    public static IReadOnlyList<CelebrationBadge> Badges(CelebrationBatch batch) =>
        batch.Custom.Select(c => new CelebrationBadge(c.Symbol, Level: 1, IsCustom: true))
            .Concat(batch.AchievementIds.Select(AchievementCatalog.Find).OfType<AchievementDefinition>()
                .Select(d => new CelebrationBadge(d.Symbol, d.Level, IsCustom: false)))
            .Take(MaxListedNames).ToArray();

    /// <summary>Texto completo para el lector de pantalla: «Has desbloqueado un logro: Primer paso.». Termina siempre en un único punto.</summary>
    public static string Announcement(CelebrationBatch batch)
    {
        var detail = Detail(batch);
        // Sin nombres conocidos, el detalle es una frase completa y no una enumeración.
        var separator = detail == AppResources.Profile_CelebrationSeeProfile ? ". " : ": ";
        return $"{Title(batch)}{separator}{detail}{(detail.EndsWith('.') ? string.Empty : ".")}";
    }
}
