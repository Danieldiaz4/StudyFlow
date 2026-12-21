using System.Globalization;
using System.Text.Json.Serialization;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary>Nombres de campo de los errores de validación de las salas (los mismos que usa la API en <c>errors</c>).</summary>
public static class RoomFields
{
    public const string StudyMinutes = "studyMinutes";
    public const string BreakMinutes = "breakMinutes";
    public const string Blocks = "blocks";
    /// <summary>Duración total del plan (más de <see cref="RoomPlan.MaxTotalMinutes"/>).</summary>
    public const string Total = "total";
    public const string Code = "code";
    /// <summary>Objetivo local elegido al crear o unirse.</summary>
    public const string GoalId = "goalId";
}

/// <summary>Tramo de tiempo UTC <c>[StartUtc, EndUtc)</c>; <see cref="EndUtc"/> null si sigue abierto.</summary>
public sealed record RoomInterval(DateTime StartUtc, DateTime? EndUtc);

public enum RoomPhaseKind
{
    /// <summary>Sin fase: la sala no ha empezado o el plan ya se cumplió.</summary>
    None,
    Study,
    Break
}

/// <summary>Fase de la sala en un tiempo de sala dado.</summary>
/// <param name="Block">Bloque de estudio actual (o el que acaba de terminar en un descanso), desde 1; 0 sin fase.</param>
/// <param name="Remaining">Lo que falta para cambiar de fase.</param>
/// <param name="RoomElapsed">Tiempo de sala (suma de los tramos en marcha), recortado a <paramref name="Total"/>.</param>
/// <param name="Total">Duración total del plan.</param>
public readonly record struct RoomPhase(RoomPhaseKind Kind, int Block, TimeSpan Remaining, TimeSpan RoomElapsed, TimeSpan Total)
{
    public TimeSpan TotalRemaining => Total > RoomElapsed ? Total - RoomElapsed : TimeSpan.Zero;
    public bool IsPlanCompleted => Total > TimeSpan.Zero && RoomElapsed >= Total;

    public static RoomPhase None(TimeSpan roomElapsed, TimeSpan total) => new(RoomPhaseKind.None, 0, TimeSpan.Zero, roomElapsed, total);
}

/// <summary>
/// Plan fijo de una sala: <see cref="Blocks"/> bloques de estudio de <see cref="StudyMinutes"/> separados por descansos de
/// <see cref="BreakMinutes"/> (sin descanso tras el último). A diferencia de <see cref="PomodoroPlan"/>, tiene fin. La fase
/// se deduce del tiempo de sala (suma de los tramos en marcha), igual que en el servidor (<c>RoomMath</c>).
/// </summary>
public sealed record RoomPlan(int StudyMinutes, int BreakMinutes, int Blocks)
{
    public const int MinStudyMinutes = 5;
    public const int MaxStudyMinutes = 90;
    public const int MinBreakMinutes = 1;
    public const int MaxBreakMinutes = 30;
    public const int MinBlocks = 1;
    public const int MaxBlocks = 8;
    public const int MaxTotalMinutes = 240;

    public static int GetTotalMinutes(int studyMinutes, int breakMinutes, int blocks) =>
        blocks * studyMinutes + Math.Max(0, blocks - 1) * breakMinutes;

    /// <summary>Errores por campo (<see cref="RoomFields"/>); vacío si el plan es válido.</summary>
    public static IReadOnlyDictionary<string, string> Validate(int studyMinutes, int breakMinutes, int blocks)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (studyMinutes is < MinStudyMinutes or > MaxStudyMinutes)
            errors[RoomFields.StudyMinutes] = string.Format(CultureInfo.CurrentCulture, AppResources.RoomPlan_StudyRangeError, MinStudyMinutes, MaxStudyMinutes);
        if (breakMinutes is < MinBreakMinutes or > MaxBreakMinutes)
            errors[RoomFields.BreakMinutes] = string.Format(CultureInfo.CurrentCulture, AppResources.RoomPlan_BreakRangeError, MinBreakMinutes, MaxBreakMinutes);
        if (blocks is < MinBlocks or > MaxBlocks)
            errors[RoomFields.Blocks] = string.Format(CultureInfo.CurrentCulture, AppResources.RoomPlan_BlocksRangeError, MinBlocks, MaxBlocks);
        if (errors.Count == 0 && GetTotalMinutes(studyMinutes, breakMinutes, blocks) > MaxTotalMinutes)
            errors[RoomFields.Total] = string.Format(CultureInfo.CurrentCulture, AppResources.RoomPlan_TotalLimitError, MaxTotalMinutes / 60);
        return errors;
    }

    public static bool IsValid(int studyMinutes, int breakMinutes, int blocks) => Validate(studyMinutes, breakMinutes, blocks).Count == 0;

    [JsonIgnore] public bool IsValidPlan => IsValid(StudyMinutes, BreakMinutes, Blocks);
    [JsonIgnore] public TimeSpan Study => TimeSpan.FromMinutes(StudyMinutes);
    [JsonIgnore] public TimeSpan Break => TimeSpan.FromMinutes(BreakMinutes);
    [JsonIgnore] public int TotalMinutes => GetTotalMinutes(StudyMinutes, BreakMinutes, Blocks);
    [JsonIgnore] public TimeSpan Total => TimeSpan.FromMinutes(TotalMinutes);
    private TimeSpan Cycle => Study + Break;

    /// <summary>Fase para un tiempo de sala. Con el plan cumplido (o un plan sin duración), <see cref="RoomPhaseKind.None"/>.</summary>
    public RoomPhase GetPhase(TimeSpan roomElapsed)
    {
        var total = Total;
        if (roomElapsed < TimeSpan.Zero) roomElapsed = TimeSpan.Zero;
        if (total <= TimeSpan.Zero || roomElapsed >= total || Cycle <= TimeSpan.Zero) return RoomPhase.None(roomElapsed < total ? roomElapsed : total, total);
        var cycles = roomElapsed.Ticks / Cycle.Ticks;
        var inCycle = TimeSpan.FromTicks(roomElapsed.Ticks % Cycle.Ticks);
        var block = (int)cycles + 1;
        return inCycle < Study
            ? new RoomPhase(RoomPhaseKind.Study, block, Study - inCycle, roomElapsed, total)
            : new RoomPhase(RoomPhaseKind.Break, block, Cycle - inCycle, roomElapsed, total);
    }

    /// <summary>Fase de la sala a partir de sus tramos y de la hora (del servidor) <paramref name="nowUtc"/>.</summary>
    public RoomPhase GetPhase(IEnumerable<RoomInterval> runs, DateTime nowUtc) => GetPhase(GetRoomElapsed(runs, nowUtc));

    /// <summary>Tiempo de sala: suma de los tramos; un tramo abierto cuenta hasta <paramref name="nowUtc"/>. No se recorta al plan.</summary>
    public static TimeSpan GetRoomElapsed(IEnumerable<RoomInterval> runs, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var total = TimeSpan.Zero;
        foreach (var run in runs)
        {
            var end = run.EndUtc ?? nowUtc;
            if (end > run.StartUtc) total += end - run.StartUtc;
        }
        return total;
    }

    /// <summary>
    /// Intervalos de reloj (UTC) en que la sala estuvo en un bloque de estudio: el plan proyectado sobre los tramos en marcha
    /// en orden. Lo que pasa del final del plan no cuenta. Un tramo abierto llega hasta <paramref name="nowUtc"/>.
    /// </summary>
    public IReadOnlyList<RoomInterval> GetStudyIntervals(IEnumerable<RoomInterval> runs, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var result = new List<RoomInterval>();
        var total = Total;
        if (total <= TimeSpan.Zero) return result;
        var roomTime = TimeSpan.Zero;
        foreach (var run in runs.OrderBy(r => r.StartUtc))
        {
            if (roomTime >= total) break;
            var end = run.EndUtc ?? nowUtc;
            if (end <= run.StartUtc) continue;
            var segmentStart = roomTime;
            var segmentEnd = roomTime + (end - run.StartUtc);
            for (var block = 0; block < Blocks; block++)
            {
                var blockStart = TimeSpan.FromTicks(Cycle.Ticks * block);
                var blockEnd = blockStart + Study;
                var from = blockStart > segmentStart ? blockStart : segmentStart;
                var to = blockEnd < segmentEnd ? blockEnd : segmentEnd;
                if (to > from) result.Add(new RoomInterval(run.StartUtc + (from - segmentStart), run.StartUtc + (to - segmentStart)));
            }
            roomTime = segmentEnd;
        }
        return result;
    }

    /// <summary>
    /// Tiempo de estudio de una persona: |unión de sus intervalos de pertenencia ∩ intervalos de estudio de la sala|. Los
    /// intervalos abiertos (de pertenencia o de la sala) llegan hasta <paramref name="nowUtc"/>.
    /// </summary>
    public TimeSpan GetStudiedTime(IEnumerable<RoomInterval> membership, IEnumerable<RoomInterval> runs, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(membership);
        var study = RoomTimeline.Union(GetStudyIntervals(runs, nowUtc), nowUtc);
        var mine = RoomTimeline.Union(membership, nowUtc);
        return RoomTimeline.Length(RoomTimeline.Intersect(mine, study));
    }

    /// <summary>Primer instante de estudio contado para la persona, o null si no estudió nada.</summary>
    public DateTime? GetFirstStudiedInstant(IEnumerable<RoomInterval> membership, IEnumerable<RoomInterval> runs, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(membership);
        var overlap = RoomTimeline.Intersect(RoomTimeline.Union(membership, nowUtc),
            RoomTimeline.Union(GetStudyIntervals(runs, nowUtc), nowUtc));
        return overlap.Count > 0 ? overlap[0].StartUtc : null;
    }
}

/// <summary>Operaciones con conjuntos de intervalos UTC.</summary>
public static class RoomTimeline
{
    /// <summary>
    /// Unión ordenada y sin solapes. Los intervalos abiertos se cierran en <paramref name="nowUtc"/>; los vacíos se omiten.
    /// Todos los resultados tienen <see cref="RoomInterval.EndUtc"/>.
    /// </summary>
    public static IReadOnlyList<RoomInterval> Union(IEnumerable<RoomInterval> intervals, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        var closed = intervals
            .Select(i => (Start: i.StartUtc, End: i.EndUtc ?? nowUtc))
            .Where(i => i.End > i.Start)
            .OrderBy(i => i.Start)
            .ToList();
        var result = new List<RoomInterval>(closed.Count);
        DateTime? start = null, end = null;
        foreach (var (s, e) in closed)
        {
            if (start is null) { start = s; end = e; continue; }
            if (s <= end) { if (e > end) end = e; continue; }
            result.Add(new RoomInterval(start.Value, end));
            start = s;
            end = e;
        }
        if (start is not null) result.Add(new RoomInterval(start.Value, end));
        return result;
    }

    /// <summary>Intersección de dos uniones (resultado de <see cref="Union"/>).</summary>
    public static IReadOnlyList<RoomInterval> Intersect(IReadOnlyList<RoomInterval> a, IReadOnlyList<RoomInterval> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var result = new List<RoomInterval>();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var aEnd = a[i].EndUtc ?? a[i].StartUtc;
            var bEnd = b[j].EndUtc ?? b[j].StartUtc;
            var from = a[i].StartUtc > b[j].StartUtc ? a[i].StartUtc : b[j].StartUtc;
            var to = aEnd < bEnd ? aEnd : bEnd;
            if (to > from) result.Add(new RoomInterval(from, to));
            if (aEnd < bEnd) i++; else j++;
        }
        return result;
    }

    /// <summary>Suma de las duraciones de intervalos cerrados (los abiertos no cuentan).</summary>
    public static TimeSpan Length(IEnumerable<RoomInterval> intervals)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        var total = TimeSpan.Zero;
        foreach (var interval in intervals)
            if (interval.EndUtc is { } end && end > interval.StartUtc) total += end - interval.StartUtc;
        return total;
    }
}
