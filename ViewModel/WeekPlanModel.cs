using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Un bloque planificado.</summary>
/// <param name="ColorIndex">Color de su tema (1 a 6).</param>
public sealed record WeekPlanBlock(BlockProgress Progress, StudyGoal Goal, string Topic, bool IsPast, bool IsToday, int ColorIndex)
{
    public bool CanStudy => IsToday && !IsDone;
    public string Title => Goal.Title;
    public bool IsDone => Progress.IsDone;
    public bool IsPartial => !IsDone && Progress.StudiedMinutes > 0;
    /// <summary>Se quedó sin terminar en un día pasado: se ve atenuado, sin color de aviso.</summary>
    public bool IsMissed => IsPast && !IsDone;
    public double Fraction => (double)Progress.StudiedSeconds / (Progress.Block.Minutes * 60);
    /// <summary>«50 min» o, a medias, «20 de 50 min».</summary>
    public string DurationLabel => IsPartial
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Session_GoalMinutes, Progress.StudiedMinutes, Progress.Block.Minutes)
        : StudyStatsService.FormatDuration(Progress.Block.Minutes);
    /// <summary>«Diagonalización, Álgebra lineal. 50 minutos. Hecho».</summary>
    public string Description
    {
        get
        {
            var state = IsDone ? AppResources.WeekPlan_StateDone
                : IsPartial ? string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_StatePartial,
                    StudyStatsService.FormatSpokenDuration(Progress.StudiedMinutes))
                : IsPast ? AppResources.WeekPlan_StateMissed
                : AppResources.WeekPlan_StatePending;
            return string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_BlockDescription,
                Title, Topic, StudyStatsService.FormatSpokenDuration(Progress.Block.Minutes), state);
        }
    }
}

/// <summary>Un día de la semana o del mes con sus bloques y lo estudiado.</summary>
public sealed class WeekPlanDay(DateTime date, DateTime today, int studiedSeconds, bool canAdd, IReadOnlyList<WeekPlanBlock> blocks)
{
    public DateTime Date { get; } = date;
    public IReadOnlyList<WeekPlanBlock> Blocks { get; } = blocks;
    public int StudiedSeconds { get; } = studiedSeconds;
    public bool IsToday { get; } = date == today;
    public bool IsPast { get; } = date < today;
    public bool CanAdd { get; } = canAdd;
    /// <summary>«Hoy» o «Mié».</summary>
    public string Name => IsToday ? AppResources.Shell_Today
        : StudyBlockPrompt.Capitalize(CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(Date.DayOfWeek).TrimEnd('.'));
    public string Number => Date.Day.ToString(CultureInfo.CurrentCulture);
    /// <summary>Los días que no han llegado no tienen nada estudiado que mostrar.</summary>
    public bool ShowStudied => IsToday || IsPast;
    public string StudiedLabel => StudyStatsService.FormatDuration(StudyStatsService.ToMinutes(StudiedSeconds));
    /// <summary>«Estudiado: 35 min», para la lista de días.</summary>
    public string StudiedLine => string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_StudiedDescription, StudiedLabel);
    public bool HasStudied => StudyStatsService.ToMinutes(StudiedSeconds) > 0;
    /// <summary>«Hoy · Martes, 29 de diciembre».</summary>
    public string LongName => IsToday ? AppResources.Shell_Today + AppResources.Common_Separator + StudyBlockPrompt.LongDay(Date)
        : StudyBlockPrompt.LongDay(Date);
    /// <summary>Qué decir de un día sin bloques; vacío si hay algo que enseñar.</summary>
    public string EmptyText => Blocks.Count > 0 ? string.Empty
        : CanAdd ? AppResources.Calendar_DayFreeHint
        : !IsPast ? AppResources.Calendar_DayFree
        : HasStudied ? string.Empty : AppResources.Calendar_DayNothing;
    public bool HasEmptyText => EmptyText.Length > 0;
    /// <summary>«Diagonalización, 50 min», un bloque por línea. Nulo si no hay ninguno.</summary>
    public string? BlocksSummary => Blocks.Count == 0 ? null
        : string.Join(Environment.NewLine, Blocks.Select(b => $"{b.Title}, {b.DurationLabel}"));
    /// <summary>«Martes, 29 de diciembre, hoy. 2 bloques. Estudiado: 35 minutos».</summary>
    public string Description
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            var day = StudyBlockPrompt.LongDay(Date);
            if (IsToday) day = string.Format(culture, AppResources.WeekPlan_TodayDescription, day);
            var text = day + ". " + (Blocks.Count == 1 ? AppResources.WeekPlan_BlockCountOne
                : string.Format(culture, AppResources.WeekPlan_BlockCountOther, Blocks.Count));
            return ShowStudied
                ? text + ". " + string.Format(culture, AppResources.WeekPlan_StudiedDescription,
                    StudyStatsService.FormatSpokenDuration(StudyStatsService.ToMinutes(StudiedSeconds)))
                : text;
        }
    }
    public string AddDescription => string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_AddDescription, StudyBlockPrompt.LongDay(Date));

    /// <summary>Se ve igual que <paramref name="other"/>: la vista no recrea la columna (y no se pierde el foco).</summary>
    internal bool LooksLike(WeekPlanDay other) => Date == other.Date && IsToday == other.IsToday && IsPast == other.IsPast
        && CanAdd == other.CanAdd && StudiedLabel == other.StudiedLabel && Blocks.Count == other.Blocks.Count
        && Blocks.Zip(other.Blocks).All(p => p.First.Description == p.Second.Description && p.First.CanStudy == p.Second.CanStudy
            && p.First.Progress.Block.Id == p.Second.Progress.Block.Id && p.First.Fraction == p.Second.Fraction);
}

/// <summary>Lo que conviene hacer ahora.</summary>
/// <param name="Minutes">Minutos del bloque que faltan, o nulo si no viene de un bloque.</param>
/// <param name="IsSession">Es la sesión en curso.</param>
public sealed record NextStep(StudyGoal Goal, string Topic, int? Minutes, bool IsSession)
{
    /// <summary>«Siguiente paso» o el estado de la sesión («Sesión en pausa»).</summary>
    public string Overline { get; init; } = AppResources.WeekPlan_Overline;
    /// <summary>Primera tarea abierta del objetivo («Tarea: ejercicios del tema 4») o vacío.</summary>
    public string Task { get; init; } = string.Empty;
    public bool HasTask => Task.Length > 0;
    public string ButtonText => IsSession ? AppResources.Main_ViewSession
        : Minutes is { } minutes ? string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_StudyFor, StudyStatsService.FormatDuration(minutes))
        : AppResources.Main_Study;
    /// <summary>«Diagonalización. Estudiar 50 minutos».</summary>
    public string ButtonDescription => Goal.Title + ". " + (Minutes is { } minutes && !IsSession
        ? string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_StudyFor, StudyStatsService.FormatSpokenDuration(minutes))
        : ButtonText);
}

/// <summary>
/// Lo planificado en Hoy en Windows (parte de <see cref="MainViewModel"/>): el siguiente paso, el calendario del mes o los
/// bloques de esta semana y la siguiente, y los que quedaron sin hacer. Si un bloque está hecho sale siempre de las sesiones, nunca se marca.
/// </summary>
public sealed class WeekPlanModel : ObservableObject
{
    /// <summary>Otros objetivos que se sugieren cuando hoy no tiene bloques.</summary>
    internal const int MaxSuggestions = 2;

    private readonly WeekPlanService _service;
    private readonly StudySessionService _session;
    private readonly IDialogService _dialogs;
    private readonly ILogger _logger;
    private readonly Func<StudyGoal, int?, Task> _study;
    private readonly WeekPlanSettingsService? _settings;
    private WeekPlan? _plan;
    private IReadOnlyList<StudyGoal> _goals = [];
    private IReadOnlyDictionary<string, string> _topics = new Dictionary<string, string>();
    private Dictionary<string, int> _topicColors = [];
    private IReadOnlyList<TodayGoalItem> _suggestions = [];
    private IReadOnlyList<BlockProgress> _pastUndone = [];
    private DateTime _pastOfferedOn;
    private int _pastGeneration;
    private int _version;
    private int _stepVersion;
    private bool _showsNextWeek;
    private NextStep? _nextStep;
    private IReadOnlyList<NextStep> _more = [];
    private string? _message;

    /// <param name="settings">Recuerda si se ve el mes o la semana.</param>
    /// <param name="study">Abre la sesión de un objetivo, con los minutos del bloque si viene de uno.</param>
    public WeekPlanModel(WeekPlanService service, StudySessionService session, IDialogService dialogs, ILogger logger,
        Func<StudyGoal, int?, Task> study, WeekPlanSettingsService? settings = null)
    {
        _settings = settings;
        ShowsMonth = settings is not { ShowsWeek: true };
        Month = new MonthPlanModel(service, CreateDay, OnErrorAsync);
        _service = service;
        _session = session;
        _dialogs = dialogs;
        _logger = logger;
        _study = study;
        StudyNextStepCommand = new AsyncRelayCommand(() => StudyAsync(NextStep), OnErrorAsync);
        StudyCommand = new AsyncRelayCommand<NextStep>(StudyAsync, OnErrorAsync);
        AddCommand = new AsyncRelayCommand<WeekPlanDay>(day => day is { CanAdd: true } ? AddAsync(day.Date) : Task.CompletedTask, OnErrorAsync);
        AddFirstCommand = new AsyncRelayCommand(() => AddAsync(FirstPlannableDay), OnErrorAsync);
        BlockActionsCommand = new AsyncRelayCommand<WeekPlanBlock>(ShowActionsAsync, OnErrorAsync);
        ShowMonthCommand = new RelayCommand(() => ShowView(month: true));
        ShowWeekCommand = new RelayCommand(() => ShowView(month: false));
        ToggleWeekCommand = new RelayCommand(ToggleWeek);
        MovePastCommand = new AsyncRelayCommand(() => ResolvePastAsync(blocks => _service.MoveAsync(blocks, _service.Today)), OnErrorAsync);
        RemovePastCommand = new AsyncRelayCommand(() => ResolvePastAsync(_service.RemoveAsync), OnErrorAsync);
        DismissPastCommand = new RelayCommand(() => SetPast([]));
    }

    // --- Siguiente paso ---

    public NextStep? NextStep
    {
        get => _nextStep;
        private set
        {
            if (!SetProperty(ref _nextStep, value)) return;
            OnPropertyChanged(nameof(HasNextStep));
            OnPropertyChanged(nameof(ShowNoActiveGoals));
        }
    }
    public bool HasNextStep => NextStep is not null;
    /// <summary>Todos los objetivos están completados o archivados.</summary>
    public bool ShowNoActiveGoals => HasGoals && NextStep is null;
    /// <summary>El resto de lo pendiente de hoy o, si hoy no tiene bloques, otros objetivos sugeridos.</summary>
    public IReadOnlyList<NextStep> More
    {
        get => _more;
        private set
        {
            if (!SetProperty(ref _more, value)) return;
            OnPropertyChanged(nameof(HasMore));
            OnPropertyChanged(nameof(ReservedRows));
        }
    }
    public bool HasMore => More.Count > 0;
    /// <summary>Filas que se ven fuera de la semana, para que sus columnas les dejen sitio en la ventana.</summary>
    public int ReservedRows => More.Count + (HasMore ? 1 : 0) + (ShowAddFirst ? 1 : 0) + (HasPast ? 2 : 0);

    // --- Mes o semana ---

    /// <summary>Se ve el calendario del mes; si no, la semana.</summary>
    public bool ShowsMonth { get; private set; }
    public bool ShowsWeek => !ShowsMonth;
    public string MonthViewDescription => ViewDescription(AppResources.Calendar_Month, ShowsMonth);
    public string WeekViewDescription => ViewDescription(AppResources.Calendar_Week, ShowsWeek);
    public MonthPlanModel Month { get; }

    // --- Semana ---

    /// <summary>La semana ya se ha leído y hay algún objetivo, aunque no esté activo.</summary>
    public bool HasGoals => _plan is not null && _goals.Count > 0;
    /// <summary>De lunes a domingo.</summary>
    public ObservableCollection<WeekPlanDay> Days { get; } = [];
    public bool ShowsNextWeek => _showsNextWeek;
    public string WeekTitle => _showsNextWeek ? AppResources.WeekPlan_NextWeek : AppResources.Main_YourWeek;
    public string WeekRange => ProgressViewModel.FormatWeekRange(ShownMonday, ShownMonday.AddDays(6));
    public string ToggleWeekText => _showsNextWeek ? AppResources.Main_ThisWeek : AppResources.WeekPlan_NextWeek;
    /// <summary>Columna de hoy (0 = lunes), o -1 si se ve la semana que viene.</summary>
    public int TodayIndex => _showsNextWeek || _plan is null ? -1 : (_plan.Today - _plan.Monday).Days;
    /// <summary>La semana que se ve no tiene bloques y hay con qué planificarla.</summary>
    public bool ShowAddFirst => ShowsWeek && _plan is not null && HasActiveGoals && Days.All(d => d.Blocks.Count == 0);
    public string AddFirstText => _showsNextWeek ? AppResources.WeekPlan_PlanMonday : AppResources.WeekPlan_PlanToday;
    /// <summary>Fallo al guardar o leer un cambio de la semana.</summary>
    public string? Message { get => _message; private set { if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(Message);

    // --- Bloques de días pasados ---

    public bool HasPast => _pastUndone.Count > 0;
    public string PastTitle => _pastUndone.Count == 1 ? AppResources.WeekPlan_PastOne
        : string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_PastOther, _pastUndone.Count);
    /// <summary>«Diagonalización, 50 min · async/await, 25 min».</summary>
    public string PastDetail => string.Join(AppResources.Common_Separator, _pastUndone.Select(b =>
        $"{FindGoal(b.Block.GoalId)?.Title}, {StudyStatsService.FormatDuration(b.RemainingMinutes)}"));

    public AsyncRelayCommand StudyNextStepCommand { get; }
    public AsyncRelayCommand<NextStep> StudyCommand { get; }
    public AsyncRelayCommand<WeekPlanDay> AddCommand { get; }
    public AsyncRelayCommand AddFirstCommand { get; }
    public AsyncRelayCommand<WeekPlanBlock> BlockActionsCommand { get; }
    public RelayCommand ShowMonthCommand { get; }
    public RelayCommand ShowWeekCommand { get; }
    public RelayCommand ToggleWeekCommand { get; }
    public AsyncRelayCommand MovePastCommand { get; }
    public AsyncRelayCommand RemovePastCommand { get; }
    public RelayCommand DismissPastCommand { get; }

    private bool HasActiveGoals => _goals.Any(g => g.IsActive);
    private DateTime ShownMonday => (_plan?.Monday ?? DBManager.WeekStartOf(_service.Today)).AddDays(_showsNextWeek ? 7 : 0);
    private DateTime FirstPlannableDay => _showsNextWeek ? ShownMonday : _service.Today;

    /// <summary>Lee los bloques y lo estudiado. Se llama a la vez que el resto de consultas de Hoy.</summary>
    public Task<WeekPlan> LoadAsync() => _service.LoadAsync();

    /// <summary>Muestra lo leído con los objetivos, los temas y las sugerencias que ya tiene Hoy.</summary>
    /// <param name="generation"><c>DBManager.DataGeneration</c>: tras restaurar una copia, los bloques ofrecidos ya no valen.</param>
    public Task ShowAsync(WeekPlan plan, IReadOnlyList<StudyGoal> goals, IReadOnlyDictionary<string, string> topics,
        IReadOnlyList<TodayGoalItem> suggestions, int generation)
    {
        _version++;
        (_goals, _topics, _suggestions) = (goals, topics, suggestions);
        _topicColors = AssignColors(topics.Keys);
        if (_pastOfferedOn != plan.Today || _pastGeneration != generation) SetPast([]);
        else SetPast(_pastUndone);
        _pastGeneration = generation;
        return ApplyAsync(plan);
    }

    /// <summary>
    /// Ofrece, todos juntos y una sola vez, los bloques de días pasados sin terminar. Quien llama se asegura de que Hoy está
    /// visible y no hay una sesión en marcha, que podría ser justo la de uno de ellos.
    /// </summary>
    public async Task OfferPastAsync()
    {
        if (_plan is not { HasUnreviewed: true } plan) return;
        _pastOfferedOn = plan.Today;
        SetPast(plan.PastUndone);
        _plan = plan with { HasUnreviewed = false, PastUndone = [] };
        try { await _service.MarkPastReviewedAsync(plan.Today); }
        catch (Exception ex) { _logger.LogWarning(ex, "No se pudieron dar por revisados los bloques pasados."); }
    }

    /// <summary>Vuelve a elegir el siguiente paso (la sesión empezó, se pausó o terminó) y busca su tarea. No lanza.</summary>
    public async Task RefreshNextStepAsync()
    {
        if (_plan is not { } plan) return;
        var version = ++_stepVersion;
        var pending = plan.Blocks.Where(b => b.Block.Date == plan.Today && !b.IsDone)
            .Select(b => (Goal: FindGoal(b.Block.GoalId), b.RemainingMinutes))
            .Where(b => b.Goal is { IsActive: true })
            .Select(b => new NextStep(b.Goal!, TopicOf(b.Goal!), b.RemainingMinutes, IsSession: false))
            .ToList();
        var suggested = _suggestions.Select(s => new NextStep(s.Goal, s.Topic, null, IsSession: false)).ToList();
        var session = _session is { HasStarted: true, Goal: { } goal } ? new NextStep(goal, TopicOf(goal), null, IsSession: true)
        {
            Overline = _session.IsRunning ? AppResources.Main_SessionRunning : AppResources.Main_SessionPaused
        } : null;

        var step = session ?? pending.FirstOrDefault() ?? suggested.FirstOrDefault();
        var plannedToday = plan.Blocks.Any(b => b.Block.Date == plan.Today && IsVisible(b));
        More = (plannedToday ? pending : suggested.Take(MaxSuggestions + 1))
            .Where(s => !ReferenceEquals(s, step) && s.Goal.Id != session?.Goal.Id)
            .Take(plannedToday ? int.MaxValue : MaxSuggestions)
            .ToList();
        // La tarea llega después: mientras tanto se conserva la que se veía si el objetivo es el mismo.
        if (step is not null && NextStep is { } shown && shown.Goal.Id == step.Goal.Id) step = step with { Task = shown.Task };
        NextStep = step;
        if (step is null) return;
        try
        {
            var task = await _service.GetNextTaskAsync(step.Goal.Id);
            if (version != _stepVersion) return;
            NextStep = step with
            {
                Task = task is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_Task, task)
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer la siguiente tarea del objetivo {GoalId}.", step.Goal.Id);
        }
    }

    private async Task ApplyAsync(WeekPlan plan)
    {
        // Si la semana que viene ya es la actual (cambió el lunes con la app abierta), se sigue viendo la misma.
        if (_showsNextWeek && _plan is { } previous && previous.Monday != plan.Monday) _showsNextWeek = false;
        _plan = plan;
        Message = null;
        ShowWeek();
        OnPropertyChanged(nameof(HasGoals));
        OnPropertyChanged(nameof(ShowNoActiveGoals));
        await RefreshNextStepAsync();
        if (ShowsMonth) await Month.LoadAsync();
    }

    private void ShowView(bool month)
    {
        if (ShowsMonth == month) return;
        ShowsMonth = month;
        if (_settings is not null) _settings.ShowsWeek = !month;
        OnPropertyChanged(nameof(ShowsMonth));
        OnPropertyChanged(nameof(ShowsWeek));
        OnPropertyChanged(nameof(MonthViewDescription));
        OnPropertyChanged(nameof(WeekViewDescription));
        OnPropertyChanged(nameof(ShowAddFirst));
        OnPropertyChanged(nameof(ReservedRows));
        // El mes solo se lee mientras se ve.
        if (month && _plan is not null) _ = Month.RefreshAsync();
    }

    private static string ViewDescription(string name, bool isSelected) =>
        isSelected ? string.Format(CultureInfo.CurrentCulture, AppResources.Calendar_Selected, name) : name;

    private void ShowWeek()
    {
        if (_plan is not { } plan) return;
        var blocks = plan.Blocks.ToLookup(b => b.Block.Date);
        for (var i = 0; i < 7; i++)
        {
            var day = CreateDay(ShownMonday.AddDays(i), plan.Today, blocks, plan.StudiedByDay);
            if (Days.Count <= i) Days.Add(day);
            else if (!Days[i].LooksLike(day)) Days[i] = day;
        }
        OnPropertyChanged(nameof(ShowsNextWeek));
        OnPropertyChanged(nameof(WeekTitle));
        OnPropertyChanged(nameof(WeekRange));
        OnPropertyChanged(nameof(ToggleWeekText));
        OnPropertyChanged(nameof(TodayIndex));
        OnPropertyChanged(nameof(ShowAddFirst));
        OnPropertyChanged(nameof(AddFirstText));
        OnPropertyChanged(nameof(ReservedRows));
    }

    private WeekPlanDay CreateDay(DateTime date, DateTime today, ILookup<DateTime, BlockProgress> blocks, IReadOnlyDictionary<DateTime, int> studied) =>
        new(date, today, studied.GetValueOrDefault(date), HasActiveGoals && date >= today && date <= _service.LastDay,
            blocks[date].Where(IsVisible).Select(b => ToBlock(b, today)).ToList());

    // Lo que falta de un objetivo completado o archivado ya no está pendiente: solo se ven sus bloques hechos.
    private bool IsVisible(BlockProgress block) => FindGoal(block.Block.GoalId) is { } goal && (goal.IsActive || block.IsDone);

    private WeekPlanBlock ToBlock(BlockProgress progress, DateTime today)
    {
        var goal = FindGoal(progress.Block.GoalId)!;
        return new WeekPlanBlock(progress, goal, TopicOf(goal), progress.Block.Date < today, progress.Block.Date == today,
            _topicColors.GetValueOrDefault(goal.TopicId, 1));
    }

    private StudyGoal? FindGoal(string id) => _goals.FirstOrDefault(g => g.Id == id);
    /// <summary>
    /// Un color por tema, el de su Id. Si ya lo tiene otro, el siguiente libre: con seis temas o menos no se repite ninguno.
    /// </summary>
    internal static Dictionary<string, int> AssignColors(IEnumerable<string> topicIds)
    {
        const int count = 6;
        var colors = new Dictionary<string, int>();
        foreach (var id in topicIds.Order(StringComparer.Ordinal))
        {
            var color = AvatarView.GetColorIndex(id);
            for (var i = 0; i < count && colors.Count < count && colors.ContainsValue(color); i++) color = color % count + 1;
            colors[id] = color;
        }
        return colors;
    }

    private string TopicOf(StudyGoal goal) => _topics.GetValueOrDefault(goal.TopicId, string.Empty);

    private void ToggleWeek()
    {
        _showsNextWeek = !_showsNextWeek;
        ShowWeek();
    }

    private Task StudyAsync(NextStep? step) => step is null ? Task.CompletedTask : _study(step.Goal, step.Minutes);

    // --- Cambios en el plan ---

    private async Task AddAsync(DateTime day)
    {
        var goals = MainViewModel.SuggestTodayGoals(_goals, null, int.MaxValue);
        if (await StudyBlockPrompt.AskGoalAsync(_dialogs, StudyBlockPrompt.LongDay(day), goals, _topics) is not { } goal) return;
        if (await StudyBlockPrompt.AskMinutesAsync(_dialogs, goal.Title) is not { } minutes) return;
        if (await StudyBlockPrompt.SaveAsync(_dialogs, _service, goal.Id, day, minutes)) await ReloadAsync();
    }

    private async Task ShowActionsAsync(WeekPlanBlock? block)
    {
        if (block is null) return;
        var study = AppResources.Main_Study;
        var move = AppResources.WeekPlan_ChangeDay;
        var resize = AppResources.WeekPlan_ChangeMinutes;
        var remove = AppResources.WeekPlan_Remove;
        List<string> options = [];
        if (block.CanStudy) options.Add(study);
        if (!block.IsDone) options.Add(move);
        options.Add(resize);

        var choice = await _dialogs.ChooseAsync(block.Title, AppResources.Common_Cancel, remove, [.. options]);
        if (choice == study) await _study(FindGoal(block.Goal.Id) ?? block.Goal, block.Progress.RemainingMinutes);
        else if (choice == move)
        {
            if (await StudyBlockPrompt.AskDayAsync(_dialogs, block.Title, _service.Today, _service.LastDay, block.Progress.Block.Date) is { } day)
                await ChangeAsync(block.Progress, () => _service.MoveAsync(new[] { block.Progress }, day));
        }
        else if (choice == resize)
        {
            if (await StudyBlockPrompt.AskMinutesAsync(_dialogs, block.Title, block.Progress.Block.Minutes) is { } minutes)
                await ChangeAsync(block.Progress, () => _service.SetMinutesAsync(block.Progress.Block.Id, minutes));
        }
        else if (choice == remove) await ChangeAsync(block.Progress, () => _service.RemoveAsync(new[] { block.Progress }));
    }

    private async Task ChangeAsync(BlockProgress block, Func<Task> change)
    {
        await change();
        // Ya se ha decidido qué hacer con él: sale del aviso de bloques pasados.
        SetPast(_pastUndone.Where(p => p.Block.Id != block.Block.Id).ToList());
        await ReloadAsync();
    }

    private async Task ResolvePastAsync(Func<IReadOnlyList<BlockProgress>, Task> resolve)
    {
        await resolve(_pastUndone);
        SetPast([]);
        await ReloadAsync();
    }

    // Los de objetivos completados, archivados o borrados no se ofrecen.
    private void SetPast(IReadOnlyList<BlockProgress> blocks)
    {
        _pastUndone = blocks.Where(b => FindGoal(b.Block.GoalId) is { IsActive: true }).ToList();
        OnPropertyChanged(nameof(HasPast));
        OnPropertyChanged(nameof(PastTitle));
        OnPropertyChanged(nameof(PastDetail));
        OnPropertyChanged(nameof(ReservedRows));
    }

    private async Task ReloadAsync()
    {
        var version = ++_version;
        var plan = await _service.LoadAsync();
        // Mientras tanto Hoy se ha recargado entera con datos más recientes.
        if (version == _version) await ApplyAsync(plan);
    }

    private Task OnErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo cambiar o abrir un bloque de la semana.");
        Message = AppResources.WeekPlan_Error;
        return Task.CompletedTask;
    }
}
