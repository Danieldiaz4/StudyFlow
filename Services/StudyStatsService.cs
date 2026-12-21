using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>Minutos estudiados de un día (fecha local).</summary>
public sealed record DayActivity(DateTime Date, int Seconds);

/// <summary>Estadísticas de estudio compartidas por Inicio y Progreso.</summary>
/// <param name="Today">Fecha local de hoy.</param>
/// <param name="Week">Lunes a domingo de la semana actual.</param>
public sealed record StudyStats(DateTime Today, int TodaySeconds, int StreakDays, IReadOnlyList<DayActivity> Week, int WeekSessions)
{
    public int WeekSeconds => Week.Sum(d => d.Seconds);
}

/// <summary>Actividad de una semana cualquiera y la de la anterior, para compararlas.</summary>
/// <param name="Days">Lunes a domingo, en fecha local.</param>
/// <param name="PreviousDaySeconds">Segundos de cada día de la semana anterior, de lunes (0) a domingo (6).</param>
public sealed record WeekActivity(IReadOnlyList<DayActivity> Days, int Sessions, IReadOnlyList<int> PreviousDaySeconds)
{
    public DateTime Monday => Days[0].Date;
    public int Seconds => Days.Sum(d => d.Seconds);
    public int PreviousWeekSeconds => PreviousDaySeconds.Sum();

    /// <summary>Segundos de la semana anterior de lunes al día <paramref name="dayIndex"/> incluido (0 = lunes).</summary>
    public int PreviousSecondsThrough(int dayIndex) => PreviousDaySeconds.Take(Math.Clamp(dayIndex, 0, 6) + 1).Sum();
}

/// <summary>Tiempo de un tema en una semana y su parte del total.</summary>
/// <param name="TopicId">Tema, o <see langword="null"/> para las sesiones de objetivos borrados.</param>
/// <param name="Share">De 0 a 1 respecto al total de la semana.</param>
public sealed record TopicShare(string? TopicId, string Name, int Seconds, double Share)
{
    public int Minutes => StudyStatsService.ToMinutes(Seconds);
    /// <summary>Porcentaje entero; los repartos pequeños se leen «&lt;1 %» en vez de «0 %».</summary>
    public string PercentLabel => IsUnderOnePercent ? AppResources.StudyStats_PercentUnderOne
        : string.Format(CultureInfo.CurrentCulture, AppResources.StudyStats_Percent, Math.Round(Share * 100, MidpointRounding.AwayFromZero));
    /// <summary>«1 h 20 min · 45 %».</summary>
    public string ValueLabel => $"{StudyStatsService.FormatDuration(Minutes)} · {PercentLabel}";
    /// <summary>«SQL: 1 hora y 20 minutos, 45 % de la semana».</summary>
    public string Description => string.Format(CultureInfo.CurrentCulture, AppResources.StudyStats_TopicShareDescription,
        Name, StudyStatsService.FormatSpokenDuration(Minutes), IsUnderOnePercent ? AppResources.StudyStats_PercentUnderOneSpoken : PercentLabel);

    private bool IsUnderOnePercent => Share is > 0 and < 0.005;
}

/// <summary>Progreso de una semana frente a una meta semanal.</summary>
/// <param name="TopicId">Tema de la meta, o <see langword="null"/> si es la global.</param>
/// <param name="IsPastWeek">La semana ya terminó: los textos van en pasado («Faltaron…»).</param>
public sealed record WeeklyGoalProgress(string? TopicId, string Name, int TargetMinutes, int StudiedSeconds, bool IsPastWeek = false)
{
    public bool IsGlobal => TopicId is null;
    // La meta se cumple con los segundos reales, no con los minutos redondeados: 29 min 30 s no cumplen 30.
    private int RemainingSeconds => Math.Max(0, TargetMinutes * 60 - StudiedSeconds);
    /// <summary>Minutos que faltan, redondeados hacia arriba.</summary>
    public int RemainingMinutes => (RemainingSeconds + 59) / 60;
    public bool IsMet => RemainingSeconds == 0;
    /// <summary>
    /// Minutos estudiados. Mientras no se cumpla, lo estudiado más lo que falta suma la meta, para que nunca se lea
    /// «30 / 30 min» junto a «Falta 1 min».
    /// </summary>
    public int StudiedMinutes => IsMet ? StudyStatsService.ToMinutes(StudiedSeconds) : TargetMinutes - RemainingMinutes;
    /// <summary>De 0 a 1.</summary>
    public double Progress => TargetMinutes <= 0 ? 0 : Math.Min(1, StudiedSeconds / (TargetMinutes * 60d));
    /// <summary>«45 / 300 min».</summary>
    public string ProgressLabel => string.Format(CultureInfo.CurrentCulture, AppResources.StudyStats_GoalProgress, StudiedMinutes, TargetMinutes);
    /// <summary>«Faltan 4 h 15 min», «Falta 1 h», «Faltaron 20 min» (semana pasada) o «¡Meta cumplida!».</summary>
    public string RemainingLabel => IsMet
        ? MetLabel
        : string.Format(CultureInfo.CurrentCulture, RemainingTemplate(RemainingMinutes), StudyStatsService.FormatDuration(RemainingMinutes));
    /// <summary>Texto para lectores de pantalla, sin abreviaturas: «SQL: 29 minutos de 30 minutos esta semana. Falta 1 minuto.».</summary>
    public string Description =>
        string.Format(CultureInfo.CurrentCulture,
            IsPastWeek ? AppResources.StudyStats_GoalDescriptionPast : AppResources.StudyStats_GoalDescriptionCurrent,
            Name, StudyStatsService.FormatSpokenDuration(StudiedMinutes), StudyStatsService.FormatSpokenDuration(TargetMinutes)) + " " +
        (IsMet ? MetLabel
            : string.Format(CultureInfo.CurrentCulture, RemainingTemplate(RemainingMinutes), StudyStatsService.FormatSpokenDuration(RemainingMinutes)) + ".");

    private static string MetLabel => AppResources.StudyStats_GoalMet;
    /// <summary>«Falta {0}», «Faltan {0}», «Faltó {0}» o «Faltaron {0}».</summary>
    private string RemainingTemplate(int minutes) => (StudyStatsService.IsSingularDuration(minutes), IsPastWeek) switch
    {
        (true, false) => AppResources.StudyStats_Remaining_One,
        (false, false) => AppResources.StudyStats_Remaining_Other,
        (true, true) => AppResources.StudyStats_RemainingPast_One,
        (false, true) => AppResources.StudyStats_RemainingPast_Other,
    };
}

/// <summary>
/// Resumen de una sesión recién guardada (pantalla de Sesión): lo que aportó a la semana y a la racha.
/// </summary>
/// <param name="WeekSeconds">Estudio de la semana actual, ya con la sesión.</param>
/// <param name="StreakDays">Racha actual, ya con la sesión.</param>
/// <param name="StreakIncreased">La sesión es la primera que cuenta hoy: la racha sube uno.</param>
/// <param name="WeeklyGoalBefore">Meta semanal global sin la sesión, o <see langword="null"/> si no hay meta.</param>
/// <param name="WeeklyGoalAfter">Meta semanal global con la sesión, o <see langword="null"/> si no hay meta.</param>
public sealed record SessionSummary(int WeekSeconds, int StreakDays, bool StreakIncreased,
    WeeklyGoalProgress? WeeklyGoalBefore, WeeklyGoalProgress? WeeklyGoalAfter)
{
    /// <summary>Racha antes de la sesión.</summary>
    public int StreakDaysBefore => StreakIncreased ? StreakDays - 1 : StreakDays;
}

/// <summary>
/// Calcula las estadísticas a partir de las sesiones terminadas con más de 0 s de estudio. Las sesiones se guardan
/// en UTC y se agrupan por la fecha local en que empezaron.
/// </summary>
public sealed class StudyStatsService(DBManager db, TimeProvider time, IAchievementService? achievements = null, ILogger<StudyStatsService>? logger = null)
{
    /// <summary>La racha se busca hasta un año atrás para no leer todo el historial.</summary>
    public const int MaxStreakDays = 366;
    /// <summary>Una semana entera: ninguna meta semanal puede pasar de aquí.</summary>
    public const int MaxWeeklyGoalMinutes = 7 * 24 * 60;
    public static string GlobalGoalName => AppResources.StudyStats_GlobalGoalName;
    /// <summary>Reparto de las sesiones cuyo objetivo o tema ya no existe.</summary>
    public static string DeletedGoalsName => AppResources.StudyStats_DeletedGoalsName;
    /// <summary>
    /// <see cref="MaxWeeklyGoalMinutes"/> para mostrar. En español, «10 080», con espacio de no separación como separador
    /// de miles (norma RAE; el «N0» de es-ES pondría «10.080»); en otro idioma, el formato de la cultura actual.
    /// </summary>
    public static string MaxWeeklyGoalMinutesLabel => MaxWeeklyGoalMinutes.ToString("N0", ThousandsFormat());

    public async Task<StudyStats> GetStatsAsync() =>
        (await LoadStatsAsync(includeHeatmap: false).ConfigureAwait(false)).Stats;

    public async Task<(StudyStats Stats, StudyHeatmap Map)> GetProgressStatsAsync()
    {
        var result = await LoadStatsAsync(includeHeatmap: true).ConfigureAwait(false);
        return (result.Stats, result.Map!);
    }

    // Racha y calendario comparten una lectura. Hoy no necesita construir el calendario.
    private async Task<(StudyStats Stats, StudyHeatmap? Map)> LoadStatsAsync(bool includeHeatmap)
    {
        var (today, monday) = CurrentWeek();
        var from = today.AddDays(-MaxStreakDays);
        var mapStart = monday.AddDays(-7 * (StudyHeatmap.Weeks - 1));
        if (includeHeatmap && mapStart < from) from = mapStart;
        var secondsByDay = await db.GetDailyStudySecondsAsync(from, monday.AddDays(6), time.LocalTimeZone).ConfigureAwait(false);
        var week = Enumerable.Range(0, 7)
            .Select(offset => monday.AddDays(offset))
            .Select(day => new DayActivity(day, secondsByDay.TryGetValue(day, out var d) ? d.Seconds : 0))
            .ToList();
        var weekSessions = secondsByDay.Where(d => d.Key >= monday && d.Key < monday.AddDays(7)).Sum(d => d.Value.Count);
        var todaySeconds = secondsByDay.TryGetValue(today, out var t) ? t.Seconds : 0;
        var stats = new StudyStats(today, todaySeconds, CountStreak(secondsByDay.Keys.ToHashSet(), today), week, weekSessions);
        return (stats, includeHeatmap ? new StudyHeatmap(today, secondsByDay) : null);
    }

    /// <summary>
    /// Progreso de la semana actual frente a cada meta: primero la global y después las de tema por nombre.
    /// Sin metas no hace más consultas.
    /// </summary>
    public Task<IReadOnlyList<WeeklyGoalProgress>> GetWeeklyGoalsAsync() => GetWeeklyGoalsAsync(CurrentWeek().Monday, weekSeconds: null, isPast: false);

    /// <summary>
    /// Días de la semana de <paramref name="monday"/> y de la semana anterior, con una sola consulta por rango
    /// (índice de <c>StartedAtUtc</c>).
    /// </summary>
    public async Task<WeekActivity> GetWeekActivityAsync(DateTime monday)
    {
        monday = DBManager.WeekStartOf(monday);
        var zone = time.LocalTimeZone;
        var previousMonday = monday.AddDays(-7);
        var byDay = await db.GetDailyStudySecondsAsync(previousMonday, monday.AddDays(6), zone).ConfigureAwait(false);
        var days = Enumerable.Range(0, 7)
            .Select(offset => monday.AddDays(offset))
            .Select(day => new DayActivity(day, byDay.TryGetValue(day, out var d) ? d.Seconds : 0))
            .ToList();
        var sessionCount = byDay.Where(d => d.Key >= monday).Sum(d => d.Value.Count);
        var previousDays = Enumerable.Range(0, 7)
            .Select(offset => byDay.TryGetValue(previousMonday.AddDays(offset), out var d) ? d.Seconds : 0)
            .ToList();
        return new WeekActivity(days, sessionCount, previousDays);
    }

    /// <summary>
    /// Reparto por tema de la semana de <paramref name="week"/>, de más a menos tiempo. Las sesiones de objetivos
    /// o temas borrados se agrupan en <see cref="DeletedGoalsName"/>. Sin estudio no hace consultas.
    /// </summary>
    public async Task<IReadOnlyList<TopicShare>> GetTopicSharesAsync(WeekActivity week)
    {
        ArgumentNullException.ThrowIfNull(week);
        var total = week.Seconds;
        if (total <= 0) return [];

        var zone = time.LocalTimeZone;
        var byTopicTask = db.GetStudiedSecondsByTopicAsync(ToUtc(week.Monday, zone), ToUtc(week.Monday.AddDays(7), zone));
        var topicsTask = db.GetTopicsAsync();
        await Task.WhenAll(byTopicTask, topicsTask).ConfigureAwait(false);
        var names = (await topicsTask.ConfigureAwait(false)).ToDictionary(t => t.Id, t => t.Name);

        var shares = new List<TopicShare>();
        var known = 0;
        foreach (var (topicId, seconds) in await byTopicTask.ConfigureAwait(false))
        {
            // Un objetivo cuyo tema ya no existe cuenta con los borrados.
            if (seconds <= 0 || !names.TryGetValue(topicId, out var name)) continue;
            known += seconds;
            shares.Add(new TopicShare(topicId, name, seconds, 0));
        }
        var deleted = Math.Max(0, total - known);
        if (deleted > 0) shares.Add(new TopicShare(null, DeletedGoalsName, deleted, 0));
        // Si terminó una sesión entre las dos lecturas, lo conocido supera el total: las partes se calculan sobre su suma.
        var sum = (double)(known + deleted);
        return shares
            .Select(s => s with { Share = s.Seconds / sum })
            .OrderByDescending(s => s.Seconds)
            .ThenBy(s => s.TopicId is null)
            .ThenBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    /// <summary>
    /// Progreso frente a las metas de la semana de <paramref name="week"/>: las actuales si es la de
    /// <paramref name="currentMonday"/> y las del historial si es anterior. Quien llama decide cuál es la semana actual,
    /// para que pantalla y metas coincidan aunque la carga cruce la medianoche del domingo.
    /// </summary>
    public Task<IReadOnlyList<WeeklyGoalProgress>> GetWeeklyGoalsAsync(WeekActivity week, DateTime currentMonday)
    {
        ArgumentNullException.ThrowIfNull(week);
        return GetWeeklyGoalsAsync(week.Monday, week.Seconds, isPast: week.Monday < currentMonday);
    }

    /// <summary>Lunes de la semana de la primera sesión con duración, o <see langword="null"/> si no hay ninguna.</summary>
    public async Task<DateTime?> GetFirstWeekStartAsync()
    {
        var first = await db.GetFirstSessionStartUtcAsync().ConfigureAwait(false);
        return first is { } utc ? DBManager.WeekStartOf(TimeZoneInfo.ConvertTimeFromUtc(utc, time.LocalTimeZone)) : null;
    }

    /// <summary>Lunes (fecha local) de la semana actual.</summary>
    public DateTime GetCurrentWeekStart() => CurrentWeek().Monday;

    /// <summary>
    /// Progreso frente a cada meta en la misma semana que <paramref name="stats"/> (lunes <c>stats.Week[0]</c>).
    /// La meta global usa <see cref="StudyStats.WeekSeconds"/>, así que coincide con el gráfico aunque cambie el día.
    /// </summary>
    public Task<IReadOnlyList<WeeklyGoalProgress>> GetWeeklyGoalsAsync(StudyStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        if (stats.Week.Count == 0) throw new ArgumentException("Las estadísticas no tienen semana.", nameof(stats));
        return GetWeeklyGoalsAsync(stats.Week[0].Date, stats.WeekSeconds, isPast: false);
    }

    /// <param name="weekSeconds">Total de la semana ya calculado, o <see langword="null"/> para consultarlo.</param>
    /// <param name="isPast">Semana ya terminada: metas del historial y textos en pasado.</param>
    private async Task<IReadOnlyList<WeeklyGoalProgress>> GetWeeklyGoalsAsync(DateTime monday, int? weekSeconds, bool isPast)
    {
        var targets = isPast
            ? await db.GetWeeklyGoalsForWeekAsync(monday).ConfigureAwait(false)
            : await db.GetWeeklyGoalsAsync().ConfigureAwait(false);
        if (targets.Count == 0) return [];

        var zone = time.LocalTimeZone;
        var fromUtc = ToUtc(monday, zone);
        var toUtc = ToUtc(monday.AddDays(7), zone);
        var global = targets.FirstOrDefault(t => t.TopicId is null);
        var hasTopicGoals = targets.Any(t => t.TopicId is not null);

        // La global cuenta todas las sesiones (también las de objetivos borrados), como GetStatsAsync.
        var globalTask = global is null ? Task.FromResult(0)
            : weekSeconds is { } known ? Task.FromResult(known)
            : db.GetStudiedSecondsTotalAsync(fromUtc, toUtc);
        var byTopicTask = hasTopicGoals ? db.GetStudiedSecondsByTopicAsync(fromUtc, toUtc) : Task.FromResult(new Dictionary<string, int>());
        var topicsTask = hasTopicGoals ? db.GetTopicsAsync() : Task.FromResult(new List<StudyTopic>());
        await Task.WhenAll(globalTask, byTopicTask, topicsTask).ConfigureAwait(false);

        var secondsByTopic = await byTopicTask.ConfigureAwait(false);
        var topicNames = (await topicsTask.ConfigureAwait(false)).ToDictionary(t => t.Id, t => t.Name);
        var progress = new List<WeeklyGoalProgress>(targets.Count);
        if (global is not null)
            progress.Add(new WeeklyGoalProgress(null, GlobalGoalName, global.Minutes, await globalTask.ConfigureAwait(false), isPast));
        foreach (var target in targets)
        {
            // Una meta de un tema que ya no existe se ignora.
            if (target.TopicId is { } topicId && topicNames.TryGetValue(topicId, out var name))
                progress.Add(new WeeklyGoalProgress(topicId, name, target.Minutes, secondsByTopic.GetValueOrDefault(topicId), isPast));
        }
        return progress.OrderByDescending(p => p.IsGlobal).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Fija la meta semanal global (<paramref name="topicId"/> nulo) o la del tema; con minutos nulos la quita.</summary>
    /// <exception cref="ArgumentException">El tema está vacío o es la clave reservada de la meta global.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Los minutos no están entre 1 y <see cref="MaxWeeklyGoalMinutes"/>.</exception>
    public async Task SaveWeeklyGoalAsync(string? topicId, int? minutes)
    {
        if (topicId is not null && (string.IsNullOrWhiteSpace(topicId)
            || string.Equals(topicId, WeeklyGoal.GlobalId, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("El tema de la meta no es válido.", nameof(topicId));
        var id = WeeklyGoal.IdFor(topicId);
        // El historial anota el cambio desde esta semana; las semanas pasadas conservan su meta.
        var monday = CurrentWeek().Monday;
        if (minutes is not { } value)
        {
            await db.DeleteWeeklyGoalAsync(id, monday).ConfigureAwait(false);
            await EvaluateAchievementsAsync().ConfigureAwait(false);
            return;
        }
        if (!IsValidWeeklyGoal(value))
            throw new ArgumentOutOfRangeException(nameof(minutes), value, $"La meta semanal debe estar entre 1 y {MaxWeeklyGoalMinutesLabel} minutos.");
        await db.SaveWeeklyGoalAsync(new WeeklyGoal { Id = id, Minutes = value }, monday).ConfigureAwait(false);
        await EvaluateAchievementsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Progreso de la meta global a partir de unas estadísticas ya calculadas, sin más consultas (Inicio).
    /// Coincide con la global de <see cref="GetWeeklyGoalsAsync(StudyStats)"/>: las dos suman las sesiones de esta semana.
    /// </summary>
    public static WeeklyGoalProgress? GetGlobalWeeklyGoal(IEnumerable<WeeklyGoal> targets, StudyStats stats) =>
        targets.FirstOrDefault(t => t.TopicId is null) is { } global
            ? new WeeklyGoalProgress(null, GlobalGoalName, global.Minutes, stats.WeekSeconds)
            : null;

    private async Task EvaluateAchievementsAsync()
    {
        if (achievements is null) return;
        try { await achievements.EvaluateAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            if (logger is not null) logger.LogWarning(ex, "Queda pendiente la evaluación de logros tras cambiar la meta.");
            else System.Diagnostics.Trace.TraceWarning("Evaluación de logros pendiente: {0}", ex);
        }
    }

    public static bool IsValidWeeklyGoal(int minutes) => minutes is >= 1 and <= MaxWeeklyGoalMinutes;

    /// <summary>
    /// Resumen de <paramref name="session"/>, ya guardada, a partir de las estadísticas leídas después de guardarla. El
    /// «antes» se deduce restando la sesión (no hace falta otra lectura antes de guardar, que además podría cruzarse con el
    /// guardado): solo cuenta en la semana si empezó en ella, y la racha sube si es lo primero que se estudia hoy.
    /// </summary>
    public static SessionSummary GetSessionSummary(StudySession session, StudyStats after, WeeklyGoalProgress? weeklyGoalAfter, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(after);
        if (after.Week.Count == 0) throw new ArgumentException("Las estadísticas no tienen semana.", nameof(after));
        var seconds = Math.Max(0, session.DurationSeconds);
        var day = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.StartedAtUtc, DateTimeKind.Utc), zone).Date;
        var monday = after.Week[0].Date;
        var inWeek = day >= monday && day < monday.AddDays(7) ? seconds : 0;
        // Sin otro estudio hoy, antes de la sesión la racha contaba hasta ayer: uno menos.
        var streakIncreased = seconds > 0 && day == after.Today && after.TodaySeconds <= seconds && after.StreakDays > 0;
        var goalBefore = weeklyGoalAfter is null ? null
            : weeklyGoalAfter with { StudiedSeconds = Math.Max(0, weeklyGoalAfter.StudiedSeconds - inWeek) };
        return new SessionSummary(after.WeekSeconds, after.StreakDays, streakIncreased, goalBefore, weeklyGoalAfter);
    }

    // Una sesión finalizada con 0 s se conserva en el historial, pero no cuenta como sesión ni como día activo
    // (racha, sesiones de la semana y actividad diaria), igual que en los logros.


    /// <summary>Hoy y el lunes de esta semana, en fecha local.</summary>
    private (DateTime Today, DateTime Monday) CurrentWeek()
    {
        var today = time.GetLocalNow().Date;
        return (today, DBManager.WeekStartOf(today));
    }

    /// <summary>
    /// Primer instante (UTC) de la fecha local. Si esa medianoche no existe por un cambio de hora, el día empieza en
    /// el primer minuto válido; si se repite, cuenta desde la primera vuelta.
    /// </summary>
    internal static DateTime ToUtc(DateTime localDate, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        if (zone.IsAmbiguousTime(local))
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime;
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>
    /// Días seguidos con alguna sesión válida hasta hoy. Si hoy aún no se ha estudiado, la racha de ayer sigue viva.
    /// </summary>
    internal static int CountStreak(IReadOnlySet<DateTime> studiedDays, DateTime today)
    {
        var day = studiedDays.Contains(today) ? today : today.AddDays(-1);
        var streak = 0;
        while (studiedDays.Contains(day) && streak < MaxStreakDays)
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    /// <summary>Redondea segundos a minutos (medio minuto hacia arriba).</summary>
    public static int ToMinutes(int seconds) => (int)Math.Round(seconds / 60d, MidpointRounding.AwayFromZero);

    /// <summary>«45 min», «2 h» o «3 h 18 min».</summary>
    public static string FormatDuration(int minutes)
    {
        var culture = CultureInfo.CurrentCulture;
        return minutes < 60
            ? string.Format(culture, AppResources.StudyStats_DurationMinutes, minutes)
            : minutes % 60 == 0 ? string.Format(culture, AppResources.StudyStats_DurationHours, minutes / 60)
            : string.Format(culture, AppResources.StudyStats_DurationHoursMinutes, minutes / 60, minutes % 60);
    }

    /// <summary>Espacio no separable (U+00A0).</summary>
    public const char NoBreakSpace = (char)0xA0;

    /// <summary>
    /// <see cref="FormatDuration"/> con espacios no separables: la cifra y su unidad nunca se parten entre líneas
    /// («2 h 45 min de 5 h» no deja la «h» sola en el móvil). Para titulares que pueden saltar de línea.
    /// </summary>
    public static string FormatDurationUnbroken(int minutes) => FormatDuration(minutes).Replace(' ', NoBreakSpace);

    /// <summary>Para lectores de pantalla: «1 minuto», «45 minutos», «1 hora», «3 horas y 18 minutos».</summary>
    public static string FormatSpokenDuration(int minutes)
    {
        var culture = CultureInfo.CurrentCulture;
        string Minutes(int m) => string.Format(culture, m == 1 ? AppResources.StudyStats_SpokenMinutes_One : AppResources.StudyStats_SpokenMinutes_Other, m);
        if (minutes < 60) return Minutes(minutes);
        var h = minutes / 60;
        var hours = string.Format(culture, h == 1 ? AppResources.StudyStats_SpokenHours_One : AppResources.StudyStats_SpokenHours_Other, h);
        return minutes % 60 == 0 ? hours : string.Format(culture, AppResources.StudyStats_SpokenHoursAndMinutes, hours, Minutes(minutes % 60));
    }

    /// <summary>
    /// La duración se lee en singular («Falta 1 min», «Falta 1 h») solo si es 1 de una única unidad;
    /// «1 h 30 min» ya es plural.
    /// </summary>
    public static bool IsSingularDuration(int minutes) => minutes is 1 or 60;

    /// <summary>En español, separador de miles con espacio de no separación (RAE); en otro idioma, el de la cultura actual.</summary>
    private static NumberFormatInfo ThousandsFormat()
    {
        var culture = CultureInfo.CurrentCulture;
        if (culture.TwoLetterISOLanguageName != "es") return culture.NumberFormat;
        var format = (NumberFormatInfo)culture.NumberFormat.Clone();
        format.NumberGroupSeparator = " ";
        return format;
    }
}
