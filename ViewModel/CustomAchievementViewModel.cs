using System.Globalization;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>CustomAchievementPage</c>: crear un logro propio o editar uno pendiente (<see cref="IdParameter"/>).
/// Las reglas (límite de pendientes, no editar uno conseguido) las decide <see cref="DBManager"/> al guardar.
/// </summary>
public sealed class CustomAchievementViewModel : BaseViewModel, IQueryAttributable
{
    public const string Route = AppRoutes.CustomAchievement;
    /// <summary>Identificador del logro que se edita. Sin él, se crea uno.</summary>
    public const string IdParameter = "customAchievementId";
    /// <summary>Tope holgado del campo: el límite real se cuenta en caracteres visibles al guardar, y se explica.</summary>
    public const int NameInputMaxLength = 120;

    private readonly DBManager _db;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly TimeProvider _time;
    private readonly ILogger<CustomAchievementViewModel> _logger;
    private string? _id;
    private bool _loaded;
    private bool _closed;
    private DateTime? _createdAtUtc;
    private string _name = string.Empty;
    private CustomAchievementFamily _family = CustomAchievementFamily.Hours;
    private AchievementSymbol _icon;
    private string _targetText = string.Empty;
    private IReadOnlyList<CustomAchievementTopicOption> _topics = new[] { CustomAchievementTopicOption.Any };
    private CustomAchievementTopicOption _selectedTopic = CustomAchievementTopicOption.Any;
    private string? _nameError;
    private string? _targetError;

    public CustomAchievementViewModel(DBManager db, INavigationService navigation, IAccessibilityAnnouncer announcer,
        TimeProvider time, ILogger<CustomAchievementViewModel> logger)
    {
        _db = db;
        _navigation = navigation;
        _announcer = announcer;
        _time = time;
        _logger = logger;
        var select = new RelayCommand<CustomAchievementFamilyOption>(option => { if (option is not null) Family = option.Family; });
        Families = new CustomAchievementFamilyOption[]
        {
            new(CustomAchievementFamily.Hours, AppResources.CustomAchievement_FamilyHours, select) { IsSelected = true },
            new(CustomAchievementFamily.Sessions, AppResources.CustomAchievement_FamilySessions, select),
            new(CustomAchievementFamily.Days, AppResources.CustomAchievement_FamilyDays, select),
            new(CustomAchievementFamily.Streak, AppResources.CustomAchievement_FamilyStreak, select)
        };
        var pick = new RelayCommand<CustomAchievementIconOption>(option => { if (option is not null) SetIcon(option.Symbol); });
        Icons = CustomAchievement.Icons.Select(i => new CustomAchievementIconOption(i, IconName(i), pick) { IsSelected = i == Symbol }).ToArray();
        SaveCommand = new(SaveAsync, OnSaveErrorAsync, () => CanEdit);
        CancelCommand = new(() => _navigation.GoToAsync(".."), OnNavigationErrorAsync);
        RetryCommand = new(InitializeAsync, OnLoadErrorAsync);
    }

    public bool IsEditing => _id is not null;
    public string Title => IsEditing ? AppResources.CustomAchievement_EditTitle : AppResources.CustomAchievement_Create;
    /// <summary>Datos cargados y nada en curso.</summary>
    public bool CanEdit => _loaded && !_closed && !IsBusy;
    /// <summary>Falló la carga: se puede repetir.</summary>
    public bool CanRetry => !_loaded && HasError;

    public string Name
    {
        get => _name;
        set
        {
            if (!SetProperty(ref _name, value ?? string.Empty)) return;
            NameError = null;
            OnPropertyChanged(nameof(PreviewName));
        }
    }

    public IReadOnlyList<CustomAchievementFamilyOption> Families { get; }

    public CustomAchievementFamily Family
    {
        get => _family;
        private set
        {
            if (!SetProperty(ref _family, value)) return;
            foreach (var option in Families) option.IsSelected = option.Family == value;
            TargetError = null;
            OnPropertyChanged(nameof(TargetLabel));
            OnPropertyChanged(nameof(TargetHelp));
            OnSymbolChanged();
            OnPropertyChanged(nameof(PreviewCondition));
        }
    }

    public string TargetText
    {
        get => _targetText;
        set
        {
            if (!SetProperty(ref _targetText, value ?? string.Empty)) return;
            TargetError = null;
            OnPropertyChanged(nameof(PreviewCondition));
        }
    }

    /// <summary>Unidad de la cifra: «Horas», «Días seguidos»…</summary>
    public string TargetLabel => Family switch
    {
        CustomAchievementFamily.Hours => AppResources.CustomAchievement_TargetHours,
        CustomAchievementFamily.Sessions => AppResources.CustomAchievement_TargetSessions,
        CustomAchievementFamily.Days => AppResources.CustomAchievement_TargetDays,
        _ => AppResources.CustomAchievement_TargetStreak
    };

    public string TargetHelp => string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_TargetRange, CustomAchievement.MaxTarget(Family));

    /// <summary>«Cualquier tema» y los que existen. El de un logro cuyo tema ya no existe se conserva como «Tema borrado».</summary>
    public IReadOnlyList<CustomAchievementTopicOption> Topics => _topics;
    public bool HasTopics => _topics.Count > 1;

    public CustomAchievementTopicOption? SelectedTopic
    {
        get => _selectedTopic;
        set
        {
            // El Picker manda nulo al cambiar su lista: no es una elección.
            if (value is null || !SetProperty(ref _selectedTopic, value)) return;
            OnPropertyChanged(nameof(PreviewCondition));
        }
    }

    /// <summary>Desde cuándo cuenta. Editar no cambia la fecha de creación.</summary>
    public string CountingNote => _createdAtUtc is { } created
        ? string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_CountsFromCreation,
            TimeZoneInfo.ConvertTimeFromUtc(created, _time.LocalTimeZone).ToString(AppResources.Common_DateLongFormat, CultureInfo.CurrentCulture))
        : IsEditing ? string.Empty : AppResources.CustomAchievement_CountsFromNow;

    /// <summary>Los dibujos que se pueden elegir. Hasta que se elige uno, está marcado el de la familia y cambia con ella.</summary>
    public IReadOnlyList<CustomAchievementIconOption> Icons { get; }
    public AchievementSymbol Symbol => new CustomAchievement { Family = Family, Icon = _icon }.Symbol;
    public string PreviewName => CustomAchievement.NormalizeName(Name) is { Length: > 0 } name ? name : AppResources.CustomAchievement_PreviewName;
    /// <summary>«40 horas de Matemáticas»; sin una cifra válida, solo la unidad.</summary>
    public string PreviewCondition => ParseTarget() is { } target
        ? CustomAchievementItem.FormatCondition(Family, target, _selectedTopic.Id is not null, _selectedTopic.IsDeleted ? null : _selectedTopic.Name)
        : TargetLabel;

    public string? NameError
    {
        get => _nameError;
        private set { if (SetProperty(ref _nameError, value)) OnPropertyChanged(nameof(HasNameError)); }
    }

    public bool HasNameError => NameError is not null;

    public string? TargetError
    {
        get => _targetError;
        private set { if (SetProperty(ref _targetError, value)) OnPropertyChanged(nameof(HasTargetError)); }
    }

    public bool HasTargetError => TargetError is not null;

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand CancelCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (_loaded || !query.TryGetValue(IdParameter, out var id)) return;
        _id = id as string;
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CountingNote));
    }

    /// <summary>Carga los temas y, al editar, el logro. Solo una vez: volver a la página no pisa lo escrito.</summary>
    public async Task InitializeAsync()
    {
        if (_loaded || IsBusy) return;
        ErrorMessage = null;
        SetBusy(true);
        try
        {
            var topics = await _db.GetTopicsAsync();
            var current = _id is null ? null : await _db.GetCustomAchievementAsync(_id);
            _loaded = true;
            if (_id is not null && current is not { IsUnlocked: false })
            {
                Close(current is null ? AppResources.CustomAchievement_NotFound : AppResources.CustomAchievement_AlreadyUnlocked);
                return;
            }
            var options = topics.Select(t => new CustomAchievementTopicOption(t.Id, t.Name)).Prepend(CustomAchievementTopicOption.Any).ToList();
            if (current?.TopicId is { } topicId && options.All(o => o.Id != topicId))
                options.Add(new(topicId, AppResources.CustomAchievement_DeletedTopic, IsDeleted: true));
            _topics = options;
            OnPropertyChanged(nameof(Topics));
            OnPropertyChanged(nameof(HasTopics));
            _selectedTopic = options.First(o => o.Id == current?.TopicId);
            // Siempre, aunque no cambie: el Picker pierde la elección al recibir la lista.
            OnPropertyChanged(nameof(SelectedTopic));
            OnPropertyChanged(nameof(PreviewCondition));
            if (current is null) return;
            _createdAtUtc = current.CreatedAtUtc;
            OnPropertyChanged(nameof(CountingNote));
            Name = current.Name;
            Family = current.Family;
            SetIcon(current.Icon);
            TargetText = current.Target.ToString(CultureInfo.CurrentCulture);
        }
        catch (Exception ex) { await OnLoadErrorAsync(ex); }
        finally { SetBusy(false); }
    }

    private async Task SaveAsync()
    {
        if (!CanEdit) return;
        ErrorMessage = null;
        var name = CustomAchievement.NormalizeName(Name);
        var target = ParseTarget();
        NameError = name.Length == 0 ? AppResources.CustomAchievement_NameRequired
            : CustomAchievement.IsNameTooLong(name) ? string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_NameTooLong, CustomAchievement.MaxNameLength)
            : null;
        TargetError = target is null ? TargetHelp : null;
        if (target is null || HasNameError)
        {
            _announcer.Announce(string.Join(' ', new[] { NameError, TargetError }.OfType<string>()));
            return;
        }

        var achievement = new CustomAchievement { Name = name, Family = Family, Target = target.Value, TopicId = _selectedTopic.Id, Icon = _icon };
        SetBusy(true);
        try
        {
            CustomAchievementSaveResult result;
            if (_id is null)
            {
                achievement.CreatedAtUtc = _time.GetUtcNow().UtcDateTime;
                result = await _db.CreateCustomAchievementAsync(achievement);
            }
            else
            {
                achievement.Id = _id;
                result = await _db.UpdateCustomAchievementAsync(achievement);
            }
            switch (result)
            {
                case CustomAchievementSaveResult.LimitReached:
                    ErrorMessage = LimitMessage;
                    _announcer.Announce(ErrorMessage);
                    return;
                case CustomAchievementSaveResult.AlreadyUnlocked:
                    Close(AppResources.CustomAchievement_AlreadyUnlocked);
                    return;
                case CustomAchievementSaveResult.NotFound:
                    Close(AppResources.CustomAchievement_NotFound);
                    return;
            }
            // Guardado: si falla la vuelta, pulsar otra vez no crea un segundo logro.
            _closed = true;
        }
        finally { SetBusy(false); }
        try { await _navigation.GoToAsync(".."); }
        catch (Exception ex) { await OnNavigationErrorAsync(ex); }
    }

    /// <summary>«Tienes 10 logros propios pendientes, el máximo…». También lo enseña Tú.</summary>
    internal static string LimitMessage =>
        string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_Limit, CustomAchievement.MaxPending);

    private void SetIcon(AchievementSymbol icon)
    {
        _icon = icon;
        OnSymbolChanged();
    }

    private void OnSymbolChanged()
    {
        foreach (var option in Icons) option.IsSelected = option.Symbol == Symbol;
        OnPropertyChanged(nameof(Symbol));
    }

    private static string IconName(AchievementSymbol symbol) => symbol switch
    {
        AchievementSymbol.Hours => AppResources.CustomAchievement_IconClock,
        AchievementSymbol.Sessions => AppResources.CustomAchievement_IconBook,
        AchievementSymbol.Days => AppResources.CustomAchievement_IconCalendar,
        AchievementSymbol.Streak => AppResources.CustomAchievement_IconSteps,
        AchievementSymbol.Goal => AppResources.CustomAchievement_IconFlag,
        AchievementSymbol.Pencil => AppResources.CustomAchievement_IconPencil,
        AchievementSymbol.Graduation => AppResources.CustomAchievement_IconGraduation,
        AchievementSymbol.Flask => AppResources.CustomAchievement_IconFlask,
        AchievementSymbol.Code => AppResources.CustomAchievement_IconCode,
        AchievementSymbol.Speech => AppResources.CustomAchievement_IconSpeech,
        AchievementSymbol.Chart => AppResources.CustomAchievement_IconChart,
        _ => AppResources.CustomAchievement_IconMusic
    };

    /// <summary>La cifra escrita, si es un entero dentro del rango de la familia.</summary>
    private int? ParseTarget() =>
        int.TryParse(TargetText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var target) &&
        CustomAchievement.IsValidTarget(Family, target) ? target : null;

    /// <summary>El logro ya no se puede editar: se explica y solo queda volver.</summary>
    private void Close(string message)
    {
        _closed = true;
        ErrorMessage = message;
        _announcer.Announce(message);
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanRetry));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private Task OnLoadErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo cargar el formulario de un logro propio.");
        _loaded = false;
        ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OnSaveErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo guardar un logro propio.");
        ErrorMessage = AppResources.CustomAchievement_SaveFailed;
        _announcer.Announce(ErrorMessage);
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo volver a Tú desde el formulario de un logro propio.");
        ErrorMessage = AppResources.Profile_NavigationFailed;
        return Task.CompletedTask;
    }
}

/// <summary>Tema elegible en el formulario; <c>ToString</c> es lo que enseña el <c>Picker</c>.</summary>
/// <param name="Id">Nulo: cualquier tema.</param>
public sealed record CustomAchievementTopicOption(string? Id, string Name, bool IsDeleted = false)
{
    public static CustomAchievementTopicOption Any => new(null, AppResources.CustomAchievement_AnyTopic);

    public override string ToString() => Name;
}

/// <summary>Opción del selector de icono.</summary>
public sealed class CustomAchievementIconOption(AchievementSymbol symbol, string name, ICommand selectCommand) : ObservableObject
{
    private bool _isSelected;

    public AchievementSymbol Symbol { get; } = symbol;
    public string Name { get; } = name;
    public ICommand SelectCommand { get; } = selectCommand;

    public bool IsSelected
    {
        get => _isSelected;
        internal set { if (SetProperty(ref _isSelected, value)) OnPropertyChanged(nameof(Description)); }
    }

    /// <summary>«Lápiz» o «Lápiz, opción elegida».</summary>
    public string Description => IsSelected ? string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_FamilySelected, Name) : Name;
}

/// <summary>Opción del selector de familia.</summary>
public sealed class CustomAchievementFamilyOption(CustomAchievementFamily family, string name, ICommand selectCommand) : ObservableObject
{
    private bool _isSelected;

    public CustomAchievementFamily Family { get; } = family;
    public string Name { get; } = name;
    public ICommand SelectCommand { get; } = selectCommand;

    public bool IsSelected
    {
        get => _isSelected;
        internal set { if (SetProperty(ref _isSelected, value)) OnPropertyChanged(nameof(Description)); }
    }

    /// <summary>«Horas» u «Horas, opción elegida».</summary>
    public string Description => IsSelected ? string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_FamilySelected, Name) : Name;
}
