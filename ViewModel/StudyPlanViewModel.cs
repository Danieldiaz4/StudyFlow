using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Filtro de la lista de Plan (píldoras Activos · Completados · Archivados).</summary>
public enum GoalFilter { Active, Completed, Archived }

public sealed class StudyPlanViewModel : BaseViewModel, IQueryAttributable, ISessionHistoryHost
{
    public const string SessionRoute = "SessionPage";
    /// <summary>Parámetro de navegación para abrir Plan con el formulario de nuevo objetivo desplegado.</summary>
    public const string NewGoalParameter = "nuevo";
    private static string InvalidMinutesMessage => AppResources.StudyPlan_InvalidMinutes;
    private static string InvalidWeeklyGoalMessage =>
        string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_InvalidWeeklyGoal, StudyStatsService.MaxWeeklyGoalMinutesLabel);

    private readonly DBManager _db;
    private readonly StudySessionService _session;
    private readonly StudyStatsService _stats;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IHapticService _haptics;
    private readonly ILogger<StudyPlanViewModel> _logger;
    private readonly IKeyboardShortcutService _shortcuts;
    private readonly WeekPlanService? _weekPlan;
    private bool _loaded;
    // DBManager.DataGeneration de la última carga completa.
    private int _loadedGeneration;
    private string _topicName = string.Empty;
    private string _goalTitle = string.Empty;
    private string _estimatedMinutes = "30";
    private GoalPriority _priority = GoalPriority.Media;
    private bool _isFormExpanded;
    private int? _globalWeeklyGoalMinutes;
    private GoalFilter _filter = GoalFilter.Active;
    private ObservableCollection<TopicGroup> _visibleTopics = [];
    private bool _isSplitView;
    private bool _formFocusPending;
    private StudyGoal? _selectedGoal;
    // Cargas del detalle: si se elige otro objetivo mientras tanto, la anterior se descarta.
    private int _detailVersion;
    private ObservableCollection<StudySession> _selectedGoalSessions = [];
    private string? _detailErrorMessage;

    /// <summary>Todos los temas con todos sus objetivos (sin filtrar): fuente de los conteos y del resumen.</summary>
    public ObservableCollection<TopicGroup> Topics { get; } = [];
    /// <summary>
    /// Lo que muestra la lista: los temas con algún objetivo del filtro elegido. Son grupos propios (no los de
    /// <see cref="Topics"/>) con las mismas instancias de <see cref="StudyGoal"/>.
    /// </summary>
    public ObservableCollection<TopicGroup> VisibleTopics { get => _visibleTopics; private set => SetProperty(ref _visibleTopics, value); }
    /// <summary>Meta semanal de todos los temas en minutos, o <see langword="null"/> si no hay.</summary>
    public int? GlobalWeeklyGoalMinutes
    {
        get => _globalWeeklyGoalMinutes;
        private set { if (SetProperty(ref _globalWeeklyGoalMinutes, value)) OnPropertyChanged(nameof(GlobalWeeklyGoalLabel)); }
    }
    /// <summary>
    /// La tarjeta de la meta global solo se muestra cuando el plan se cargó bien;
    /// tras un error, «Sin meta» podría ser falso.
    /// </summary>
    public bool ShowGlobalWeeklyGoal => _loaded;
    /// <summary>«300 min por semana» o «Sin meta».</summary>
    public string GlobalWeeklyGoalLabel => GlobalWeeklyGoalMinutes is { } minutes
        ? string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_GlobalWeeklyGoalLabel, minutes)
        : AppResources.StudyPlan_NoGoal;
    public string TopicName { get => _topicName; set => SetProperty(ref _topicName, value); }
    public string GoalTitle { get => _goalTitle; set => SetProperty(ref _goalTitle, value); }
    public string EstimatedMinutes { get => _estimatedMinutes; set => SetProperty(ref _estimatedMinutes, value); }
    public GoalPriority Priority { get => _priority; set => SetProperty(ref _priority, value); }
    public bool IsFormExpanded
    {
        get => _isFormExpanded;
        set { if (SetProperty(ref _isFormExpanded, value)) NotifyDetailPane(); }
    }
    /// <summary>«5 objetivos · 3 temas».</summary>
    public string Summary
    {
        get
        {
            var goals = Topics.Sum(t => t.Count);
            var topics = Topics.Count == 1
                ? AppResources.StudyPlan_TopicCountOne
                : string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_TopicCountOther, Topics.Count);
            return $"{TopicGroup.FormatGoalCount(goals)} · {topics}";
        }
    }
    public override bool IsEmpty => Topics.Count == 0;

    // ---------- Filtro ----------

    public GoalFilter SelectedFilter
    {
        get => _filter;
        set
        {
            if (!SetProperty(ref _filter, value)) return;
            RebuildVisibleTopics();
            OnPropertyChanged(nameof(ActiveFilterDescription));
            OnPropertyChanged(nameof(CompletedFilterDescription));
            OnPropertyChanged(nameof(ArchivedFilterDescription));
            // En lista y detalle, el elegido que ya no está en la lista deja paso al primero del filtro.
            if (_isSplitView && (_selectedGoal is null || !Matches(_selectedGoal))) SelectFirstVisibleGoal();
        }
    }
    public int ActiveCount => AllGoals.Count(g => g.IsActive);
    public int CompletedCount => AllGoals.Count(g => g.IsCompleted);
    public int ArchivedCount => AllGoals.Count(g => g.IsArchived);
    /// <summary>«Activos (3)».</summary>
    public string ActiveFilterLabel => string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_FilterActive, ActiveCount);
    public string CompletedFilterLabel => string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_FilterCompleted, CompletedCount);
    public string ArchivedFilterLabel => string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_FilterArchived, ArchivedCount);
    public string ActiveFilterDescription => FilterDescription(ActiveFilterLabel, GoalFilter.Active);
    public string CompletedFilterDescription => FilterDescription(CompletedFilterLabel, GoalFilter.Completed);
    public string ArchivedFilterDescription => FilterDescription(ArchivedFilterLabel, GoalFilter.Archived);
    /// <summary>Las píldoras solo tienen sentido con algún objetivo.</summary>
    public bool ShowFilters => _loaded && AllGoals.Any();
    /// <summary>Hay objetivos, pero ninguno del filtro elegido.</summary>
    public bool ShowFilterEmptyState => ShowFilters && VisibleTopics.Count == 0;
    public string FilterEmptyMessage => _filter switch
    {
        GoalFilter.Completed => AppResources.StudyPlan_FilterEmptyCompleted,
        GoalFilter.Archived => AppResources.StudyPlan_FilterEmptyArchived,
        _ => AppResources.StudyPlan_FilterEmptyActive
    };

    // ---------- Lista y detalle (ventana Expandida) ----------

    /// <summary>Ventana Expandida (≥ 1008): lista a la izquierda y detalle o formulario a la derecha.</summary>
    public bool IsSplitView => _isSplitView;
    /// <summary>En móvil y tablet, «Más acciones» en cada tarjeta; en escritorio las acciones están en el detalle.</summary>
    public bool ShowCardMenu => !_isSplitView;
    public StudyGoal? SelectedGoal => _selectedGoal;
    /// <summary>Se puede añadir el objetivo elegido a la semana de Hoy (solo en Windows y si está activo).</summary>
    public bool CanPlanSelectedGoal => CanPlan(_selectedGoal);
    public string SelectedTopicName => _selectedGoal is { } goal
        ? Topics.FirstOrDefault(t => t.Topic.Id == goal.TopicId)?.Name ?? string.Empty
        : string.Empty;
    /// <summary>Sesiones del objetivo elegido, de la más reciente a la más antigua.</summary>
    public ObservableCollection<StudySession> SelectedGoalSessions { get => _selectedGoalSessions; private set => SetProperty(ref _selectedGoalSessions, value); }
    public string SelectedSessionCountLabel => SelectedGoalSessions.Count.ToString(CultureInfo.CurrentCulture);
    /// <summary>Minutos estimados que faltan («40 min»); 0 si ya se estudió todo.</summary>
    public string SelectedRemainingLabel => _selectedGoal is { } goal
        ? StudyStatsService.FormatDuration(Math.Max(0, goal.EstimatedMinutes - goal.StudiedMinutes))
        : string.Empty;
    /// <summary>Fecha de la última sesión («13 oct») o «Ninguna».</summary>
    public string SelectedLastSessionLabel => SelectedGoalSessions.Count > 0 ? SelectedGoalSessions[0].DateLabel : AppResources.StudyPlan_DetailNone;
    public string SelectedRingDescription => _selectedGoal is { } goal
        ? string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_DetailRingDescription, goal.StudiedMinutes, goal.EstimatedMinutes)
        : string.Empty;
    public bool HasSelectedSessions => SelectedGoalSessions.Count > 0;
    public bool ShowSelectedHistoryEmpty =>_selectedGoal is not null && SelectedGoalSessions.Count == 0 && !HasDetailError;
    public string? DetailErrorMessage
    {
        get => _detailErrorMessage;
        private set { if (SetProperty(ref _detailErrorMessage, value)) { OnPropertyChanged(nameof(HasDetailError)); OnPropertyChanged(nameof(ShowSelectedHistoryEmpty)); } }
    }
    public bool HasDetailError => !string.IsNullOrEmpty(DetailErrorMessage);
    public bool ShowDetail => _selectedGoal is not null && !IsFormExpanded;
    public bool ShowDetailForm => IsFormExpanded;
    public bool ShowDetailPlaceholder => _selectedGoal is null && !IsFormExpanded;

    /// <summary>
    /// Se pide abrir el formulario de nuevo objetivo (botón flotante, cabecera o Ctrl+N): la vista lleva el foco al
    /// primer campo. Es solo de vista; el estado ya está en <see cref="IsFormExpanded"/>.
    /// </summary>
    public event EventHandler? NewGoalFormRequested;

    public AsyncRelayCommand AddCommand { get; }
    public RelayCommand ToggleFormCommand { get; }
    public RelayCommand NewGoalCommand { get; }
    public RelayCommand CancelFormCommand { get; }
    public RelayCommand<GoalPriority> SelectPriorityCommand { get; }
    public RelayCommand<GoalFilter> SelectFilterCommand { get; }
    public AsyncRelayCommand<StudyGoal> SelectGoalCommand { get; }
    public AsyncRelayCommand<StudyGoal> MoreActionsCommand { get; }
    public AsyncRelayCommand<StudyGoal> EditCommand { get; }
    public AsyncRelayCommand<StudyGoal> CompleteCommand { get; }
    public AsyncRelayCommand<StudyGoal> ArchiveCommand { get; }
    public AsyncRelayCommand<StudyGoal> UnarchiveCommand { get; }
    public AsyncRelayCommand<StudyGoal> StartSessionCommand { get; }
    /// <summary>Añade un bloque del objetivo a la semana de Hoy: pide el día y los minutos.</summary>
    public AsyncRelayCommand<StudyGoal> PlanBlockCommand { get; }
    public AsyncRelayCommand EditGlobalWeeklyGoalCommand { get; }
    public AsyncRelayCommand<TopicGroup> EditTopicWeeklyGoalCommand { get; }

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }

    public StudyPlanViewModel(DBManager db, StudySessionService session, StudyStatsService stats, IDialogService dialogs,
        INavigationService navigation, IHapticService haptics, ILogger<StudyPlanViewModel> logger, IKeyboardShortcutService shortcuts,
        UserAvatarModel? currentUser = null, WeekPlanService? weekPlan = null)
    {
        _weekPlan = weekPlan;
        CurrentUser = currentUser;
        _db = db;
        _session = session;
        _stats = stats;
        _dialogs = dialogs;
        _navigation = navigation;
        _haptics = haptics;
        _logger = logger;
        _shortcuts = shortcuts;
        Topics.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(Summary)); NotifyEmptyChanged(); };
        AddCommand = new AsyncRelayCommand(AddGoalAsync, OnUnexpectedErrorAsync);
        ToggleFormCommand = new RelayCommand(() => IsFormExpanded = !IsFormExpanded);
        NewGoalCommand = new RelayCommand(OpenNewGoalForm);
        CancelFormCommand = new RelayCommand(CancelForm);
        SelectPriorityCommand = new RelayCommand<GoalPriority>(priority => Priority = priority);
        SelectFilterCommand = new RelayCommand<GoalFilter>(filter => SelectedFilter = filter);
        SelectGoalCommand = new AsyncRelayCommand<StudyGoal>(SelectGoalAsync, OnUnexpectedErrorAsync);
        MoreActionsCommand = new AsyncRelayCommand<StudyGoal>(ShowMoreActionsAsync, OnUnexpectedErrorAsync);
        EditCommand = new AsyncRelayCommand<StudyGoal>(EditGoalAsync, OnUnexpectedErrorAsync);
        CompleteCommand = new AsyncRelayCommand<StudyGoal>(goal => UpdateStatusAsync(goal, GoalStatus.Completado), OnUnexpectedErrorAsync);
        ArchiveCommand = new AsyncRelayCommand<StudyGoal>(goal => UpdateStatusAsync(goal, GoalStatus.Archivado), OnUnexpectedErrorAsync);
        UnarchiveCommand = new AsyncRelayCommand<StudyGoal>(goal => UpdateStatusAsync(goal, UnarchivedStatus(goal)), OnUnexpectedErrorAsync);
        StartSessionCommand = new AsyncRelayCommand<StudyGoal>(StartSessionAsync, OnUnexpectedErrorAsync);
        PlanBlockCommand = new AsyncRelayCommand<StudyGoal>(PlanBlockAsync, OnUnexpectedErrorAsync);
        SessionActionsCommand = new AsyncRelayCommand<StudySession>(ShowSessionActionsAsync, OnUnexpectedErrorAsync);
        EditGlobalWeeklyGoalCommand = new AsyncRelayCommand(
            () => EditWeeklyGoalAsync(null, AppResources.StudyPlan_ScopeAllTopics, GlobalWeeklyGoalMinutes, minutes => GlobalWeeklyGoalMinutes = minutes),
            OnUnexpectedErrorAsync);
        EditTopicWeeklyGoalCommand = new AsyncRelayCommand<TopicGroup>(
            group => group is null
                ? Task.CompletedTask
                : EditWeeklyGoalAsync(group.Topic.Id, string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_ScopeTopic, group.Name),
                    group.WeeklyGoalMinutes, minutes => SetTopicWeeklyGoal(group.Topic.Id, minutes)),
            OnUnexpectedErrorAsync);
    }

    private IEnumerable<StudyGoal> AllGoals => Topics.SelectMany(t => t);

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(NewGoalParameter, out var value) && value is true) OpenNewGoalForm();
    }

    /// <summary>
    /// La página avisa del ancho de la ventana. Con ventana Expandida se pasa a lista y detalle: el objetivo elegido
    /// se marca y, si no hay ninguno, se elige el primero de la lista.
    /// </summary>
    public void SetWindowWidth(double width)
    {
        var split = AdaptiveBreakpoints.FromWidth(width) == WindowSizeClass.Expanded;
        if (split == _isSplitView) return;
        _isSplitView = split;
        OnPropertyChanged(nameof(IsSplitView));
        OnPropertyChanged(nameof(ShowCardMenu));
        // El borde de «elegido» solo se ve en lista y detalle.
        if (_selectedGoal is not null) _selectedGoal.IsSelected = split;
        else if (split && _loaded) SelectFirstVisibleGoal();
    }

    /// <summary>Al ocultarse la página deja de escuchar los atajos de teclado.</summary>
    public void Suspend() => _shortcuts.ShortcutInvoked -= OnShortcutInvoked;

    private void OnShortcutInvoked(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut != KeyboardShortcut.NewGoal) return;
        e.Handled = true;
        OpenNewGoalForm();
    }

    private void OpenNewGoalForm()
    {
        IsFormExpanded = true;
        RequestFormFocus();
    }

    // Sin la página escuchando (aún no ha aparecido), la petición queda pendiente hasta InitializeAsync.
    private void RequestFormFocus()
    {
        _formFocusPending = NewGoalFormRequested is null;
        NewGoalFormRequested?.Invoke(this, EventArgs.Empty);
    }

    public async Task InitializeAsync()
    {
        // Ctrl+N abre el formulario de nuevo objetivo mientras la página está visible.
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _shortcuts.ShortcutInvoked += OnShortcutInvoked;
        await LoadPlanAsync();
        // «Nuevo objetivo» desde Hoy (ApplyQueryAttributes) llega antes de que la página escuche: se pide el foco ahora,
        // con la lista ya cargada.
        if (_formFocusPending && IsFormExpanded) RequestFormFocus();
        else _formFocusPending = false;
    }

    private async Task LoadPlanAsync()
    {
        if (IsBusy) return;
        // Tras restaurar una copia (Tus datos) los temas y objetivos en memoria ya no existen: se recarga todo.
        if (_loaded && _loadedGeneration == _db.DataGeneration) { await RefreshStudiedTimeAsync(); return; }
        var generation = _db.DataGeneration;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var topicsTask = _db.GetTopicsAsync();
            var goalsTask = _db.GetGoalsAsync();
            var studiedTask = _db.GetStudiedSecondsByGoalAsync();
            var weeklyGoalsTask = _db.GetWeeklyGoalsAsync();
            await Task.WhenAll(topicsTask, goalsTask, studiedTask, weeklyGoalsTask);
            var studied = await studiedTask;
            var goals = await goalsTask;
            foreach (var goal in goals) goal.StudiedSeconds = studied.GetValueOrDefault(goal.Id);
            var goalsByTopic = goals.ToLookup(g => g.TopicId);
            var weeklyGoals = (await weeklyGoalsTask).ToDictionary(g => g.Id, g => g.Minutes);
            GlobalWeeklyGoalMinutes = weeklyGoals.TryGetValue(WeeklyGoal.GlobalId, out var global) ? global : null;
            SetSelectedGoal(null);
            Topics.Clear();
            // Mismo criterio que InsertSorted, para que el orden no cambie al volver a abrir la app.
            foreach (var topic in (await topicsTask).OrderBy(t => t.Name, StringComparer.CurrentCulture))
                Topics.Add(new TopicGroup(topic, goalsByTopic[topic.Id])
                {
                    WeeklyGoalMinutes = weeklyGoals.TryGetValue(topic.Id, out var minutes) ? minutes : null
                });
            OnPropertyChanged(nameof(Summary));
            _loaded = true;
            _loadedGeneration = generation;
            OnPropertyChanged(nameof(ShowGlobalWeeklyGoal));
            RebuildVisibleTopics();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cargar el plan de estudio.");
            ErrorMessage = AppResources.StudyPlan_LoadError;
        }
        finally
        {
            IsBusy = false;
        }
        if (_loaded && _isSplitView && _selectedGoal is null && FirstVisibleGoal is { } first) await ShowGoalAsync(first);
    }

    // El plan se carga una vez; al volver a la pestaña se actualizan el tiempo estudiado y el estado, que pueden
    // haber cambiado desde otra pantalla (p. ej. una sesión empezada desde Inicio pone el objetivo «en progreso»).
    // Sin esto, editar el objetivo aquí guardaría el estado antiguo.
    private async Task RefreshStudiedTimeAsync()
    {
        try
        {
            var studiedTask = _db.GetStudiedSecondsByGoalAsync();
            var goalsTask = _db.GetGoalsAsync();
            await Task.WhenAll(studiedTask, goalsTask);
            var studied = await studiedTask;
            var saved = (await goalsTask).ToDictionary(g => g.Id);
            var statusChanged = false;
            foreach (var goal in AllGoals)
            {
                goal.StudiedSeconds = studied.GetValueOrDefault(goal.Id);
                if (saved.TryGetValue(goal.Id, out var current) && current.Status != goal.Status)
                {
                    goal.Status = current.Status;
                    statusChanged = true;
                }
                KeepSessionGoalInSync(goal);
            }
            // Solo se rehace la lista si algún objetivo cambió de filtro: así no se pierde la posición al volver.
            if (statusChanged) RebuildVisibleTopics();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo actualizar el tiempo estudiado de los objetivos.");
        }
        // Una sesión terminada en Sesión cambia el historial del objetivo elegido.
        if (_selectedGoal is not null) await LoadSelectedSessionsAsync();
    }

    private void CancelForm()
    {
        TopicName = GoalTitle = string.Empty;
        EstimatedMinutes = "30";
        Priority = GoalPriority.Media;
        IsFormExpanded = false;
    }

    private async Task AddGoalAsync()
    {
        if (await SaveFormAsync() is not null)
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_SavedTitle, AppResources.StudyPlan_GoalAdded);
    }

    /// <summary>Valida y guarda el mismo formulario en Plan y durante la primera ejecución.</summary>
    internal async Task<StudyGoal?> SaveFormAsync()
    {
        if (string.IsNullOrWhiteSpace(TopicName) || string.IsNullOrWhiteSpace(GoalTitle))
        { await _dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle, AppResources.StudyPlan_TopicAndGoalRequired); return null; }
        if (!int.TryParse(EstimatedMinutes, out var minutes) || minutes < 1)
        { await _dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle, InvalidMinutesMessage); return null; }

        var name = TopicName.Trim();
        var group = Topics.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        var newTopic = group is null ? new StudyTopic { Name = name } : null;
        var goal = new StudyGoal { TopicId = (group?.Topic ?? newTopic!).Id, Title = GoalTitle.Trim(), EstimatedMinutes = minutes, Priority = Priority };
        try
        {
            await _db.SaveGoalAsync(goal, newTopic);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar el objetivo {Title}.", goal.Title);
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_SaveFailedTitle, AppResources.StudyPlan_SaveGoalFailed);
            return null;
        }

        if (group is null) InsertSorted(Topics, group = new TopicGroup(newTopic!, []));
        group.Add(goal);
        OnPropertyChanged(nameof(Summary));
        // El objetivo nuevo está activo: si la lista mostraba otro filtro, vuelve a Activos para que se vea.
        if (_filter != GoalFilter.Active) SelectedFilter = GoalFilter.Active;
        else SyncVisibility(goal);
        CancelForm();
        if (_isSplitView) await ShowGoalAsync(goal);
        return goal;
    }

    private static void InsertSorted(ObservableCollection<TopicGroup> groups, TopicGroup group)
    {
        var index = 0;
        while (index < groups.Count && string.Compare(groups[index].Name, group.Name, StringComparison.CurrentCulture) < 0) index++;
        groups.Insert(index, group);
    }

    private bool Matches(StudyGoal goal) => _filter switch
    {
        GoalFilter.Completed => goal.IsCompleted,
        GoalFilter.Archived => goal.IsArchived,
        _ => goal.IsActive
    };

    private string FilterDescription(string label, GoalFilter filter) => filter == _filter
        ? string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_FilterSelected, label)
        : label;

    /// <summary>Rehace la lista visible con el filtro elegido (una sola notificación a la lista).</summary>
    private void RebuildVisibleTopics()
    {
        var visible = new ObservableCollection<TopicGroup>();
        foreach (var group in Topics)
        {
            var goals = group.Where(Matches).ToList();
            if (goals.Count > 0) visible.Add(new TopicGroup(group.Topic, goals) { WeeklyGoalMinutes = group.WeeklyGoalMinutes });
        }
        VisibleTopics = visible;
        NotifyCountsChanged();
    }

    /// <summary>
    /// Pone o quita un objetivo de la lista visible tras crearlo o cambiar su estado, sin rehacer la lista entera.
    /// Conserva el orden de <see cref="Topics"/>.
    /// </summary>
    private void SyncVisibility(StudyGoal goal)
    {
        var source = Topics.FirstOrDefault(t => t.Topic.Id == goal.TopicId);
        var visible = VisibleTopics.FirstOrDefault(t => t.Topic.Id == goal.TopicId);
        if (source is not null && Matches(goal))
        {
            if (visible is null)
                InsertSorted(VisibleTopics, visible = new TopicGroup(source.Topic, []) { WeeklyGoalMinutes = source.WeeklyGoalMinutes });
            if (!visible.Contains(goal))
            {
                // Posición: cuántos de los visibles van antes que él en el tema completo.
                var before = source.TakeWhile(g => !ReferenceEquals(g, goal)).ToHashSet();
                visible.Insert(visible.Count(before.Contains), goal);
            }
        }
        else if (visible is not null && visible.Remove(goal) && visible.Count == 0)
        {
            VisibleTopics.Remove(visible);
        }
        NotifyCountsChanged();
    }

    private void NotifyCountsChanged()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(ArchivedCount));
        OnPropertyChanged(nameof(ActiveFilterLabel));
        OnPropertyChanged(nameof(CompletedFilterLabel));
        OnPropertyChanged(nameof(ArchivedFilterLabel));
        OnPropertyChanged(nameof(ActiveFilterDescription));
        OnPropertyChanged(nameof(CompletedFilterDescription));
        OnPropertyChanged(nameof(ArchivedFilterDescription));
        OnPropertyChanged(nameof(ShowFilters));
        OnPropertyChanged(nameof(ShowFilterEmptyState));
        OnPropertyChanged(nameof(FilterEmptyMessage));
    }

    private void SetTopicWeeklyGoal(string topicId, int? minutes)
    {
        foreach (var group in Topics.Concat(VisibleTopics).Where(g => g.Topic.Id == topicId)) group.WeeklyGoalMinutes = minutes;
    }

    private StudyGoal? FirstVisibleGoal => VisibleTopics.SelectMany(t => t).FirstOrDefault();

    private void SelectFirstVisibleGoal()
    {
        // No cierra el formulario: solo cambia lo que el detalle mostrará al cerrarlo. ShowGoalAsync no lanza.
        if (FirstVisibleGoal is { } first) _ = ShowGoalAsync(first);
        else SetSelectedGoal(null);
    }

    // ---------- Detalle ----------

    private async Task SelectGoalAsync(StudyGoal? goal)
    {
        // En móvil una tarjeta no abre nada: el detalle es solo de la ventana Expandida.
        if (goal is null || !_isSplitView) return;
        IsFormExpanded = false;
        await ShowGoalAsync(goal);
    }

    private async Task ShowGoalAsync(StudyGoal goal)
    {
        if (ReferenceEquals(goal, _selectedGoal)) return;
        SetSelectedGoal(goal);
        await LoadSelectedSessionsAsync();
    }

    private void SetSelectedGoal(StudyGoal? goal)
    {
        if (_selectedGoal is not null)
        {
            _selectedGoal.IsSelected = false;
            _selectedGoal.PropertyChanged -= OnSelectedGoalChanged;
        }
        _selectedGoal = goal;
        if (goal is not null)
        {
            goal.IsSelected = _isSplitView;
            goal.PropertyChanged += OnSelectedGoalChanged;
        }
        _detailVersion++;
        DetailErrorMessage = null;
        SelectedGoalSessions = [];
        OnPropertyChanged(nameof(SelectedGoal));
        OnPropertyChanged(nameof(SelectedTopicName));
        OnPropertyChanged(nameof(CanPlanSelectedGoal));
        NotifySelectedGoalFigures();
        NotifyDetailPane();
    }

    private void OnSelectedGoalChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudyGoal.StudiedMinutes) or nameof(StudyGoal.EstimatedMinutes)) NotifySelectedGoalFigures();
        else if (e.PropertyName == nameof(StudyGoal.IsActive)) OnPropertyChanged(nameof(CanPlanSelectedGoal));
    }

    private async Task LoadSelectedSessionsAsync()
    {
        if (_selectedGoal is not { } goal) return;
        var version = ++_detailVersion;
        try
        {
            var sessions = await _db.GetSessionsForGoalAsync(goal.Id);
            if (version != _detailVersion) return;
            // Las filas forman una tarjeta: la última la cierra.
            if (sessions.Count > 0) sessions[^1].IsLastInHistory = true;
            DetailErrorMessage = null;
            SelectedGoalSessions = new ObservableCollection<StudySession>(sessions);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cargar el historial del objetivo {GoalId}.", goal.Id);
            if (version == _detailVersion) DetailErrorMessage = AppResources.Session_HistoryLoadError;
        }
        NotifySelectedGoalFigures();
    }

    private void NotifySelectedGoalFigures()
    {
        OnPropertyChanged(nameof(SelectedSessionCountLabel));
        OnPropertyChanged(nameof(HasSelectedSessions));
        OnPropertyChanged(nameof(SelectedRemainingLabel));
        OnPropertyChanged(nameof(SelectedLastSessionLabel));
        OnPropertyChanged(nameof(SelectedRingDescription));
        OnPropertyChanged(nameof(ShowSelectedHistoryEmpty));
    }

    private void NotifyDetailPane()
    {
        OnPropertyChanged(nameof(ShowDetail));
        OnPropertyChanged(nameof(ShowDetailForm));
        OnPropertyChanged(nameof(ShowDetailPlaceholder));
    }

    // ---------- Acciones de un objetivo ----------

    /// <summary>«Más acciones» de una tarjeta en móvil: hoja de acciones nativa con las que admite su estado.</summary>
    private async Task ShowMoreActionsAsync(StudyGoal? goal)
    {
        if (goal is null) return;
        var edit = AppResources.Common_Edit;
        var complete = AppResources.StudyPlan_Complete;
        var archive = AppResources.StudyPlan_Archive;
        var unarchive = AppResources.StudyPlan_Unarchive;
        var plan = AppResources.WeekPlan_AddToWeek;
        var options = new List<string>();
        if (CanPlan(goal)) options.Add(plan);
        if (goal.IsNotArchived) options.Add(edit);
        if (goal.IsActive) options.Add(complete);
        // Archivar saca el objetivo de la lista: va como opción destructiva (en rojo en iOS). Desarchivar, como una más.
        if (goal.IsArchived) options.Add(unarchive);

        var choice = await _dialogs.ChooseAsync(goal.Title, AppResources.Common_Cancel, goal.IsArchived ? null : archive, [.. options]);
        if (choice == edit) await EditGoalAsync(goal);
        else if (choice == complete) await UpdateStatusAsync(goal, GoalStatus.Completado);
        else if (choice == archive) await UpdateStatusAsync(goal, GoalStatus.Archivado);
        else if (choice == unarchive) await UpdateStatusAsync(goal, UnarchivedStatus(goal));
        else if (choice == plan) await PlanBlockAsync(goal);
    }

    /// <summary>«•••» de una fila del historial: corregir la duración (se recarga al volver) o borrarla.</summary>
    public ICommand SessionActionsCommand { get; }

    private async Task ShowSessionActionsAsync(StudySession? session)
    {
        if (session is not null &&
            await SessionHistoryActions.RunAsync(_dialogs, _navigation, _session, session) == SessionHistoryAction.Deleted)
            await RefreshStudiedTimeAsync();
    }

    private bool CanPlan(StudyGoal? goal) => _weekPlan is { IsSupported: true } && goal is { IsActive: true };

    private async Task PlanBlockAsync(StudyGoal? goal)
    {
        if (_weekPlan is not { } plan || !CanPlan(goal)) return;
        if (await StudyBlockPrompt.AskDayAsync(_dialogs, goal!.Title, plan.Today, plan.LastDay) is not { } day) return;
        if (await StudyBlockPrompt.AskMinutesAsync(_dialogs, StudyBlockPrompt.LongDay(day)) is not { } minutes) return;
        if (await StudyBlockPrompt.SaveAsync(_dialogs, plan, goal.Id, day, minutes))
            await _dialogs.ShowAlertAsync(AppResources.WeekPlan_AddedTitle, string.Format(CultureInfo.CurrentCulture,
                AppResources.WeekPlan_AddedMessage, goal.Title, StudyStatsService.FormatDuration(minutes), StudyBlockPrompt.LongDay(day)));
    }

    // Vuelve a «en progreso» si ya tenía sesiones; si no, a «por empezar».
    private static GoalStatus UnarchivedStatus(StudyGoal? goal) =>
        goal?.StudiedSeconds > 0 ? GoalStatus.EnProgreso : GoalStatus.PorEmpezar;

    private async Task EditGoalAsync(StudyGoal? goal)
    {
        if (goal is null) return;
        var title = await _dialogs.PromptAsync(AppResources.StudyPlan_EditGoalTitle, AppResources.StudyPlan_EditGoalName, goal.Title);
        if (string.IsNullOrWhiteSpace(title)) return;
        var duration = await _dialogs.PromptAsync(AppResources.StudyPlan_EditDurationTitle, AppResources.StudyPlan_EditDurationMessage, goal.EstimatedMinutes.ToString(CultureInfo.CurrentCulture), keyboard: Keyboard.Numeric);
        if (duration is null) return;
        if (!int.TryParse(duration, out var minutes) || minutes < 1)
        { await _dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle, InvalidMinutesMessage); return; }

        var (previousTitle, previousMinutes) = (goal.Title, goal.EstimatedMinutes);
        goal.Title = title.Trim();
        goal.EstimatedMinutes = minutes;
        try
        {
            await _db.SaveGoalAsync(goal);
        }
        catch (Exception ex)
        {
            goal.Title = previousTitle;
            goal.EstimatedMinutes = previousMinutes;
            _logger.LogError(ex, "No se pudo editar el objetivo {GoalId}.", goal.Id);
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_ErrorTitle, AppResources.StudyPlan_EditFailed);
            return;
        }
        KeepSessionGoalInSync(goal);
    }

    private async Task UpdateStatusAsync(StudyGoal? goal, GoalStatus status)
    {
        if (goal is null || goal.Status == status) return;
        if (status == GoalStatus.Archivado && !await _dialogs.ConfirmAsync(AppResources.StudyPlan_ArchiveTitle, AppResources.StudyPlan_ArchiveMessage, AppResources.StudyPlan_Archive)) return;
        var previousStatus = goal.Status;
        goal.Status = status;
        try
        {
            await _db.SaveGoalAsync(goal);
        }
        catch (Exception ex)
        {
            goal.Status = previousStatus;
            _logger.LogError(ex, "No se pudo cambiar el estado del objetivo {GoalId} a {Status}.", goal.Id, status);
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_ErrorTitle, AppResources.StudyPlan_UpdateFailed);
            return;
        }
        KeepSessionGoalInSync(goal);
        // Con el filtro, el objetivo sale de la lista (o entra); en escritorio el detalle lo sigue mostrando.
        SyncVisibility(goal);
        if (status == GoalStatus.Completado) _haptics.Perform(HapticKind.Click);
        await _dialogs.ShowAlertAsync(AppResources.StudyPlan_UpdatedTitle, status switch
        {
            GoalStatus.Completado => AppResources.StudyPlan_GoalCompleted,
            GoalStatus.Archivado => AppResources.StudyPlan_GoalArchived,
            _ => AppResources.StudyPlan_GoalRestored
        });
    }

    /// <summary>Pide los minutos de la meta semanal; vacío la quita y cancelar no cambia nada.</summary>
    private async Task EditWeeklyGoalAsync(string? topicId, string scope, int? current, Action<int?> apply)
    {
        var text = await _dialogs.PromptAsync(AppResources.StudyPlan_WeeklyGoal,
            string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_WeeklyGoalPrompt, scope),
            current?.ToString(CultureInfo.CurrentCulture) ?? string.Empty, keyboard: Keyboard.Numeric);
        if (text is null) return;
        int? minutes = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!int.TryParse(text.Trim(), out var value) || !StudyStatsService.IsValidWeeklyGoal(value))
            { await _dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle, InvalidWeeklyGoalMessage); return; }
            minutes = value;
        }
        if (minutes == current) return;
        try
        {
            await _stats.SaveWeeklyGoalAsync(topicId, minutes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar la meta semanal de {Scope}.", topicId ?? WeeklyGoal.GlobalId);
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_SaveFailedTitle, AppResources.StudyPlan_WeeklyGoalSaveFailed);
            return;
        }
        apply(minutes);
    }

    // Si la sesión se recuperó al abrir la app, su objetivo es otra instancia: se le pasa esta, con el estado
    // y los datos recién guardados, para que la sesión no permita empezar otra con un objetivo ya completado.
    private void KeepSessionGoalInSync(StudyGoal goal)
    {
        if (_session.Goal?.Id == goal.Id) _session.SelectGoal(goal);
    }

    private async Task StartSessionAsync(StudyGoal? goal)
    {
        if (goal is null) return;
        try
        {
            await _session.RestoreAsync();
        }
        catch (Exception ex)
        {
            // SessionPage vuelve a intentarlo y muestra el error si persiste.
            _logger.LogWarning(ex, "No se pudo comprobar si hay una sesión en curso.");
        }
        if (!_session.CanSelect(goal))
        {
            await _dialogs.ShowAlertAsync(AppResources.Main_SessionRunning,
                string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_FinishOtherSession, _session.Goal?.Title));
            return;
        }
        await _navigation.GoToAsync(SessionRoute, new Dictionary<string, object> { [SessionViewModel.GoalParameter] = goal });
    }

    private async Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en el plan de estudio.");
        await _dialogs.ShowAlertAsync(AppResources.StudyPlan_ErrorTitle, AppResources.StudyPlan_UnexpectedError);
    }
}
