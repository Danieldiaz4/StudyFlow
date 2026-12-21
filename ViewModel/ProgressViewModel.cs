using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

public sealed class ProgressViewModel : BaseViewModel
{
    /// <summary>Pestaña de Plan, donde se fijan las metas semanales.</summary>
    public const string PlanRoute = AppRoutes.Plan;
    /// <summary>Alto máximo de una barra; el resto del área (196) es para el valor de encima.</summary>
    internal const double MaxBarHeight = 160;
    internal const double MinBarHeight = 4;
    private static string EmptySummary => AppResources.Progress_EmptySummary;
    private static string PastEmptySummary => AppResources.Progress_PastEmptySummary;
    private static string LoadError => AppResources.Progress_LoadError;
    private static string WeekChangeError => AppResources.Progress_WeekChangeError;

    private readonly StudyStatsService _stats;
    private readonly DBManager _db;
    private readonly ILogger<ProgressViewModel> _logger;

    private DateTime _today;
    private DateTime _currentMonday;
    private DateTime _firstMonday;
    /// <summary>Semana elegida; <see langword="null"/> hasta la primera carga.</summary>
    private DateTime? _selectedMonday;
    private IReadOnlyList<WeekDayProgress> _weekDays = [];
    private string _weekRange = string.Empty;
    private string _weekTitle = AppResources.Progress_ThisWeek;
    private string _weeklyMinutes = "0";
    private string _weeklyMinutesUnit = AppResources.Progress_MinutesUnit_Other;
    private string _weeklySummary = EmptySummary;
    private string _weekComparison = string.Empty;
    private string _weeklySessions = "0";
    private string _weeklySessionsLabel = AppResources.Progress_Sessions_Other;
    private string _pendingGoals = "0";
    private string _pendingGoalsLabel = AppResources.Progress_Pending_Other;
    private string _streakDays = "0";
    private string _streakLabel = AppResources.Progress_StreakDays_Other;
    private string _chartDescription = string.Empty;
    private int _weekSessionCount;
    private IReadOnlyList<WeeklyGoalProgress> _weeklyGoals = [];
    private bool _showWeeklyGoalsHint;
    private IReadOnlyList<TopicShareSegment> _topicShares = [];
    private string _weekComparisonDescription = string.Empty;
    private double? _dailyGoalLineHeight;
    private string _dailyGoalLabel = string.Empty;
    /// <summary>Se pidió recargar (Appearing) mientras otra carga estaba en curso.</summary>
    private bool _reloadPending;
    private StudyHeatmap? _heatmap;
    public StudyHeatmap? Heatmap
    {
        get => _heatmap;
        private set
        {
            if (value is not null && _heatmap?.HasSameActivity(value) == true) return;
            if (!SetProperty(ref _heatmap, value)) return;
            OnPropertyChanged(nameof(HasHeatmap));
            OnPropertyChanged(nameof(HeatmapSummary));
        }
    }
    public bool HasHeatmap => Heatmap is not null;
    public string HeatmapSummary => Heatmap is not { } map ? string.Empty
        : map.ActiveDays == 0 ? AppResources.Heatmap_Empty
        : string.Format(CultureInfo.CurrentCulture, AppResources.Heatmap_Summary, map.ActiveDays, map.BestStreak);

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }

    public ProgressViewModel(StudyStatsService stats, DBManager db, INavigationService navigation, ILogger<ProgressViewModel> logger,
        UserAvatarModel? currentUser = null)
    {
        CurrentUser = currentUser;
        _stats = stats;
        _db = db;
        _logger = logger;
        OpenPlanCommand = new(
            () => navigation.GoToAsync(PlanRoute),
            ex => { logger.LogError(ex, "No se pudo abrir Plan desde Progreso."); return Task.CompletedTask; });
        // ChangeWeekAsync ya gestiona sus errores; este manejador solo recoge lo inesperado.
        Func<Exception, Task> onError = ex => { logger.LogError(ex, "Error inesperado al cambiar de semana en Progreso."); return Task.CompletedTask; };
        PreviousWeekCommand = new(() => ChangeWeekAsync(-7), onError, () => CanGoPrevious);
        NextWeekCommand = new(() => ChangeWeekAsync(7), onError, () => CanGoNext);
    }

    /// <summary>Metas semanales con su progreso: primero la global y después las de cada tema.</summary>
    public IReadOnlyList<WeeklyGoalProgress> WeeklyGoals
    {
        get => _weeklyGoals;
        private set
        {
            if (!SetProperty(ref _weeklyGoals, value)) return;
            OnPropertyChanged(nameof(HasWeeklyGoals));
            OnPropertyChanged(nameof(ShowWeeklyGoalsCard));
        }
    }
    public bool HasWeeklyGoals => WeeklyGoals.Count > 0;
    /// <summary>Pista «Fija una meta…»: solo en la semana actual, cuando la carga terminó bien y no hay metas.</summary>
    public bool ShowWeeklyGoalsHint
    {
        get => _showWeeklyGoalsHint;
        private set { if (SetProperty(ref _showWeeklyGoalsHint, value)) OnPropertyChanged(nameof(ShowWeeklyGoalsCard)); }
    }
    /// <summary>La tarjeta «Metas semanales» no se muestra vacía mientras carga ni tras un error.</summary>
    public bool ShowWeeklyGoalsCard => HasWeeklyGoals || ShowWeeklyGoalsHint;
    /// <summary>Reparto por tema de la semana elegida, de más a menos tiempo: segmentos de la barra apilada y leyenda.</summary>
    public IReadOnlyList<TopicShareSegment> TopicShares
    {
        get => _topicShares;
        private set { if (SetProperty(ref _topicShares, value)) OnPropertyChanged(nameof(HasTopicShares)); }
    }
    public bool HasTopicShares => TopicShares.Count > 0;
    /// <summary>«Ir a Plan» desde la pista, para fijar la primera meta.</summary>
    public AsyncRelayCommand OpenPlanCommand { get; }
    /// <summary>Semana anterior, hasta la de la primera sesión.</summary>
    public AsyncRelayCommand PreviousWeekCommand { get; }
    /// <summary>Semana siguiente, hasta la actual.</summary>
    public AsyncRelayCommand NextWeekCommand { get; }
    public bool CanGoPrevious => !IsBusy && _selectedMonday is { } monday && monday > _firstMonday;
    public bool CanGoNext => !IsBusy && _selectedMonday is { } monday && monday < _currentMonday;
    public bool IsCurrentWeek => _selectedMonday is not { } monday || monday >= _currentMonday;
    public IReadOnlyList<WeekDayProgress> WeekDays { get => _weekDays; private set => SetProperty(ref _weekDays, value); }
    /// <summary>«Semana del 12 al 18 de octubre».</summary>
    public string WeekRange { get => _weekRange; private set => SetProperty(ref _weekRange, value); }
    /// <summary>«Esta semana», «Semana pasada» o «Hace 3 semanas».</summary>
    public string WeekTitle { get => _weekTitle; private set => SetProperty(ref _weekTitle, value); }
    public string WeeklyMinutes { get => _weeklyMinutes; private set => SetProperty(ref _weeklyMinutes, value); }
    public string WeeklyMinutesUnit { get => _weeklyMinutesUnit; private set => SetProperty(ref _weeklyMinutesUnit, value); }
    /// <summary>«3 h 18 min de estudio».</summary>
    public string WeeklySummary { get => _weeklySummary; private set => SetProperty(ref _weeklySummary, value); }
    /// <summary>«35 min más que la semana anterior (+25 %)»; vacío si ninguna de las dos tiene estudio.</summary>
    public string WeekComparison
    {
        get => _weekComparison;
        private set { if (SetProperty(ref _weekComparison, value)) OnPropertyChanged(nameof(HasWeekComparison)); }
    }
    public bool HasWeekComparison => !string.IsNullOrEmpty(WeekComparison);
    /// <summary>La comparación sin símbolos, para lectores de pantalla: «35 minutos más que la semana anterior, un 25 % más».</summary>
    public string WeekComparisonDescription { get => _weekComparisonDescription; private set => SetProperty(ref _weekComparisonDescription, value); }
    public string WeeklySessions { get => _weeklySessions; private set => SetProperty(ref _weeklySessions, value); }
    public string WeeklySessionsLabel { get => _weeklySessionsLabel; private set => SetProperty(ref _weeklySessionsLabel, value); }
    public string PendingGoals { get => _pendingGoals; private set => SetProperty(ref _pendingGoals, value); }
    public string PendingGoalsLabel { get => _pendingGoalsLabel; private set => SetProperty(ref _pendingGoalsLabel, value); }
    public string StreakDays { get => _streakDays; private set => SetProperty(ref _streakDays, value); }
    public string StreakLabel { get => _streakLabel; private set => SetProperty(ref _streakLabel, value); }
    /// <summary>Descripción accesible del gráfico con los minutos de cada día.</summary>
    public string ChartDescription { get => _chartDescription; private set => SetProperty(ref _chartDescription, value); }
    /// <summary>
    /// Altura en el gráfico (desde la base de las barras) de la meta diaria: meta semanal global ÷ 7. Es un dato derivado de
    /// la meta semanal de la semana elegida, no una meta propia; null si esa semana no tiene meta global.
    /// </summary>
    public double? DailyGoalLineHeight
    {
        get => _dailyGoalLineHeight;
        private set
        {
            if (!SetProperty(ref _dailyGoalLineHeight, value)) return;
            OnPropertyChanged(nameof(HasDailyGoalLine));
            OnPropertyChanged(nameof(DailyGoalLineOffset));
        }
    }
    public bool HasDailyGoalLine => DailyGoalLineHeight is not null;
    /// <summary>Desplazamiento vertical (hacia arriba) de la línea, colocada en la base de las barras.</summary>
    public double DailyGoalLineOffset => -(DailyGoalLineHeight ?? 0);
    /// <summary>«Meta diaria: 43 min».</summary>
    public string DailyGoalLabel { get => _dailyGoalLabel; private set => SetProperty(ref _dailyGoalLabel, value); }
    public override bool IsEmpty => _weekSessionCount == 0;

    /// <summary>
    /// Recalcula al mostrar la pantalla. Conserva la semana elegida; si era la actual y ha empezado otra, pasa a la nueva.
    /// </summary>
    public Task InitializeAsync() => LoadAsync(LoadError, clearOnError: true, load: async () =>
    {
        var followsCurrent = IsCurrentWeek;
        var statsTask = _stats.GetProgressStatsAsync();
        var pendingTask = _db.CountPendingGoalsAsync();
        var firstWeekTask = _stats.GetFirstWeekStartAsync();
        await Task.WhenAll(statsTask, pendingTask, firstWeekTask);
        var (current, map) = await statsTask;
        Heatmap = map;

        // Misma semana que la racha y «hoy», aunque la carga cruce la medianoche del domingo.
        _today = current.Today;
        _currentMonday = current.Week[0].Date;
        _firstMonday = await firstWeekTask is { } first && first < _currentMonday ? first : _currentMonday;
        var selected = followsCurrent || _selectedMonday is not { } kept ? _currentMonday : kept;
        _selectedMonday = selected < _firstMonday ? _firstMonday : selected;

        var pendingGoals = await pendingTask;
        PendingGoals = pendingGoals.ToString();
        PendingGoalsLabel = pendingGoals == 1 ? AppResources.Progress_Pending_One : AppResources.Progress_Pending_Other;
        StreakDays = current.StreakDays.ToString();
        StreakLabel = current.StreakDays == 1 ? AppResources.Progress_StreakDays_One : AppResources.Progress_StreakDays_Other;
        await LoadWeekAsync(_selectedMonday.Value);
    });

    /// <summary>
    /// Si falla, se sigue viendo la semana anterior entera: <see cref="LoadWeekAsync"/> no cambia nada hasta tener todos
    /// los datos, y la semana elegida solo cambia tras una carga correcta.
    /// </summary>
    private Task ChangeWeekAsync(int days) => LoadAsync(WeekChangeError, clearOnError: false, load: async () =>
    {
        if (_selectedMonday is not { } monday) return;
        var target = monday.AddDays(days);
        if (target < _firstMonday || target > _currentMonday) return;
        await LoadWeekAsync(target);
        _selectedMonday = target;
    });

    /// <summary>Carga con los estados de ocupado y error; una sola carga a la vez.</summary>
    /// <param name="clearOnError">Vacía metas y reparto para no mostrar datos antiguos junto al error.</param>
    private async Task LoadAsync(string errorMessage, bool clearOnError, Func<Task> load)
    {
        if (IsBusy)
        {
            // Un Appearing durante un cambio de semana no se pierde: se recarga al terminar.
            if (clearOnError) _reloadPending = true;
            return;
        }
        IsBusy = true;
        NotifyNavigationChanged();
        ErrorMessage = null;
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo calcular el progreso semanal.");
            if (clearOnError)
            {
                WeeklyGoals = [];
                Heatmap = null;
                TopicShares = [];
                ShowWeeklyGoalsHint = false;
            }
            ErrorMessage = errorMessage;
        }
        finally
        {
            IsBusy = false;
            NotifyNavigationChanged();
        }
        if (_reloadPending)
        {
            _reloadPending = false;
            await InitializeAsync();
        }
    }

    /// <summary>Gráfico, totales, comparación, reparto por tema y metas de la semana de <paramref name="monday"/>.</summary>
    private async Task LoadWeekAsync(DateTime monday)
    {
        var week = await _stats.GetWeekActivityAsync(monday);
        var sharesTask = _stats.GetTopicSharesAsync(week);
        var goalsTask = _stats.GetWeeklyGoalsAsync(week, _currentMonday);
        await Task.WhenAll(sharesTask, goalsTask);

        var isCurrent = monday >= _currentMonday;
        WeeklyGoals = await goalsTask;
        ShowWeeklyGoalsHint = isCurrent && !HasWeeklyGoals;
        TopicShares = (await sharesTask).Select((share, index) => new TopicShareSegment(share, index)).ToList();

        WeekTitle = FormatWeekTitle((int)((_currentMonday - monday).TotalDays / 7));
        WeekRange = FormatWeekRange(week.Days[0].Date, week.Days[^1].Date);
        var totalMinutes = StudyStatsService.ToMinutes(week.Seconds);
        WeeklyMinutes = totalMinutes.ToString();
        WeeklyMinutesUnit = totalMinutes == 1 ? AppResources.Progress_MinutesUnit_One : AppResources.Progress_MinutesUnit_Other;
        WeeklySummary = week.Sessions > 0
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Progress_StudyTotal, StudyStatsService.FormatDuration(totalMinutes))
            : isCurrent ? EmptySummary : PastEmptySummary;
        // La semana actual va a medias: se compara con la anterior hasta el mismo día (el domingo, entera).
        var todayIndex = ((int)_today.DayOfWeek + 6) % 7;
        var (previousSeconds, untilDay) = isCurrent && todayIndex < 6
            ? (week.PreviousSecondsThrough(todayIndex), DayName(todayIndex))
            : (week.PreviousWeekSeconds, null);
        WeekComparison = FormatComparison(week.Seconds, previousSeconds, untilDay);
        WeekComparisonDescription = FormatSpokenComparison(week.Seconds, previousSeconds, untilDay);
        WeeklySessions = week.Sessions.ToString();
        WeeklySessionsLabel = week.Sessions == 1 ? AppResources.Progress_Sessions_One : AppResources.Progress_Sessions_Other;
        _weekSessionCount = week.Sessions;
        NotifyEmptyChanged();

        // Altura y valor salen de los mismos minutos redondeados: un día con menos de medio minuto no dibuja barra.
        var minutes = week.Days.Select(d => (d.Date, Minutes: StudyStatsService.ToMinutes(d.Seconds))).ToList();
        var dailyGoal = DailyGoalMinutes(WeeklyGoals);
        // Con meta, la escala llega al menos a la meta diaria para que la línea quepa en el gráfico.
        var scale = Math.Max(minutes.Max(d => d.Minutes), dailyGoal ?? 0);
        WeekDays = minutes
            .Select(d => new WeekDayProgress(d.Date, d.Minutes, BarHeight(d.Minutes, scale), _today))
            .ToList();
        DailyGoalLineHeight = dailyGoal is { } goal && scale > 0 ? MaxBarHeight * goal / scale : null;
        var dailyGoalLabel = dailyGoal is { } daily
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Progress_DailyGoalLine,
                StudyStatsService.FormatDuration((int)Math.Round(daily, MidpointRounding.AwayFromZero)))
            : string.Empty;
        DailyGoalLabel = dailyGoalLabel;
        // El rango va en mitad de la frase: solo baja la inicial («semana del…»; en inglés, «week of October…»).
        var culture = CultureInfo.CurrentCulture;
        var range = WeekRange.Length == 0 ? WeekRange : char.ToLower(WeekRange[0], culture) + WeekRange[1..];
        var description = string.Format(culture, AppResources.Progress_ChartDescription, range, string.Join(", ", WeekDays.Select(d =>
            string.Format(culture, d.IsFuture ? AppResources.Progress_ChartDayNoData : AppResources.Progress_ChartDayMinutes,
                DayName(d.ColumnIndex), d.Minutes))));
        ChartDescription = dailyGoal is null
            ? description
            : string.Format(culture, AppResources.Progress_ChartDescriptionWithGoal, description, dailyGoalLabel);
    }

    /// <summary>Meta diaria derivada (meta semanal global ÷ 7) de las metas de la semana, o null sin meta global.</summary>
    internal static double? DailyGoalMinutes(IEnumerable<WeeklyGoalProgress> goals) =>
        goals.FirstOrDefault(g => g.IsGlobal) is { TargetMinutes: > 0 } global ? global.TargetMinutes / 7d : null;

    private void NotifyNavigationChanged()
    {
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(IsCurrentWeek));
        PreviousWeekCommand.NotifyCanExecuteChanged();
        NextWeekCommand.NotifyCanExecuteChanged();
    }

    // Escala respecto al día con más estudio (o a la meta diaria, si es mayor); un día con poco tiempo conserva una barra visible.
    private static double BarHeight(int minutes, double scale) =>
        minutes == 0 ? MinBarHeight : Math.Max(8, MaxBarHeight * minutes / scale);

    /// <summary>Nombre del día en la cultura actual (lunes = 0): «miércoles» en español, «Wednesday» en inglés.</summary>
    private static string DayName(int columnIndex) =>
        CultureInfo.CurrentCulture.DateTimeFormat.GetDayName((DayOfWeek)((columnIndex + 1) % 7));

    internal static string FormatWeekTitle(int weeksAgo) => weeksAgo switch
    {
        <= 0 => AppResources.Progress_ThisWeek,
        1 => AppResources.Progress_LastWeek,
        _ => string.Format(CultureInfo.CurrentCulture, AppResources.Progress_WeeksAgo, weeksAgo),
    };

    /// <summary>
    /// Compara con la semana anterior en minutos redondeados: «35 min más que la semana anterior (+25 %)»,
    /// «1 h menos que la semana anterior (−50 %)», «Igual que la semana anterior» o «La semana anterior no hubo estudio».
    /// Con <paramref name="untilDay"/> (semana actual a medias) añade «hasta el miércoles».
    /// </summary>
    internal static string FormatComparison(int seconds, int previousSeconds, string? untilDay = null)
    {
        var minutes = StudyStatsService.ToMinutes(seconds);
        var previous = StudyStatsService.ToMinutes(previousSeconds);
        var culture = CultureInfo.CurrentCulture;
        var until = Until(untilDay);
        if (previous == 0) return minutes == 0 ? string.Empty : string.Format(culture, AppResources.Progress_ComparisonNoPrevious, until);
        var difference = minutes - previous;
        if (difference == 0) return string.Format(culture, AppResources.Progress_ComparisonSame, until);
        var percent = Percent(difference, previous);
        return difference > 0
            ? string.Format(culture, AppResources.Progress_ComparisonMore, StudyStatsService.FormatDuration(difference), until, percent)
            : string.Format(culture, AppResources.Progress_ComparisonLess, StudyStatsService.FormatDuration(-difference), until, percent);
    }

    /// <summary>Como <see cref="FormatComparison"/>, sin abreviaturas ni símbolos.</summary>
    internal static string FormatSpokenComparison(int seconds, int previousSeconds, string? untilDay = null)
    {
        var minutes = StudyStatsService.ToMinutes(seconds);
        var previous = StudyStatsService.ToMinutes(previousSeconds);
        var difference = minutes - previous;
        if (previous == 0 || difference == 0) return FormatComparison(seconds, previousSeconds, untilDay);
        var template = difference > 0 ? AppResources.Progress_SpokenComparisonMore : AppResources.Progress_SpokenComparisonLess;
        return string.Format(CultureInfo.CurrentCulture, template,
            StudyStatsService.FormatSpokenDuration(Math.Abs(difference)), Until(untilDay), Percent(difference, previous));
    }

    /// <summary>« hasta el miércoles» (con el espacio delante), o vacío si se compara la semana entera.</summary>
    private static string Until(string? untilDay) =>
        untilDay is null ? string.Empty : " " + string.Format(CultureInfo.CurrentCulture, AppResources.Progress_UntilDay, untilDay);

    private static int Percent(int difference, int previous) =>
        (int)Math.Round(Math.Abs(difference) * 100d / previous, MidpointRounding.AwayFromZero);

    /// <summary>«Semana del 12 al 18 de octubre» o «Semana del 28 de septiembre al 4 de octubre».</summary>
    internal static string FormatWeekRange(DateTime monday, DateTime sunday)
    {
        var culture = CultureInfo.CurrentCulture;
        if (monday.Month == sunday.Month)
            return string.Format(culture, AppResources.Progress_WeekRangeSameMonth, monday, sunday);
        var format = AppResources.Common_DateDayMonthFormat;
        return string.Format(culture, AppResources.Progress_WeekRange, monday.ToString(format, culture), sunday.ToString(format, culture));
    }
}

/// <summary>
/// Tema de la barra apilada del reparto y de su leyenda. El color sale de <see cref="ColorIndex"/> (1 a 6, en la página);
/// la leyenda lleva siempre el nombre y el valor, así que el tema no se distingue solo por color.
/// </summary>
public sealed class TopicShareSegment(TopicShare share, int index)
{
    public const int PaletteSize = 6;
    public string Name => share.Name;
    public string ValueLabel => share.ValueLabel;
    public string Description => share.Description;
    /// <summary>Peso del segmento en la barra (su parte del total).</summary>
    public float Grow { get; } = (float)Math.Max(share.Share, 0.001);
    /// <summary>1 a <see cref="PaletteSize"/>, en el orden del reparto.</summary>
    public int ColorIndex { get; } = index % PaletteSize + 1;
}

public sealed class WeekDayProgress(DateTime date, int minutes, double barHeight, DateTime today)
{
    public DateTime Date { get; } = date;
    /// <summary>Columna del gráfico: lunes = 0 … domingo = 6.</summary>
    public int ColumnIndex { get; } = ((int)date.DayOfWeek + 6) % 7;
    /// <summary>Inicial del día, de los recursos: "ddd" da «M» tanto para martes como para miércoles.</summary>
    public string Label => AppResources.Progress_DayInitials.Split(',')[ColumnIndex];
    public int Minutes { get; } = minutes;
    public double BarHeight { get; } = barHeight;
    public bool HasActivity => Minutes > 0;
    public bool IsToday { get; } = date == today;
    /// <summary>Días que aún no han llegado: barra discontinua y «–».</summary>
    public bool IsFuture { get; } = date > today;
    public bool IsPast => !IsToday && !IsFuture;
    public string ValueLabel => IsFuture ? "–" : Minutes.ToString();
}
