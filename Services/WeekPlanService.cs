using StudyFlow.Data;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>Un bloque con lo que ya se ha estudiado de él ese día.</summary>
/// <param name="StudiedSeconds">Nunca más que la duración del bloque.</param>
public sealed record BlockProgress(StudyBlock Block, int StudiedSeconds)
{
    public bool IsDone => StudiedSeconds >= Block.Minutes * 60;
    /// <summary>Minutos que faltan, redondeados hacia arriba.</summary>
    public int RemainingMinutes => (Block.Minutes * 60 - StudiedSeconds + 59) / 60;
    /// <summary>Minutos enteros estudiados: con los que faltan suman la duración del bloque.</summary>
    public int StudiedMinutes => Block.Minutes - RemainingMinutes;
}

/// <summary>Lo planificado y lo estudiado de la semana actual y la siguiente.</summary>
/// <param name="Blocks">Bloques de las dos semanas, por día y en orden.</param>
/// <param name="PastUndone">Bloques de días pasados sin terminar que aún no se han ofrecido.</param>
/// <param name="HasUnreviewed">Hay bloques pasados sin revisar, aunque estén hechos.</param>
public sealed record WeekPlan(DateTime Today, IReadOnlyList<BlockProgress> Blocks, IReadOnlyDictionary<DateTime, int> StudiedByDay,
    IReadOnlyList<BlockProgress> PastUndone, bool HasUnreviewed)
{
    public DateTime Monday => DBManager.WeekStartOf(Today);
}

/// <summary>
/// Bloques de estudio planificados por día. La tabla es común, pero la semana solo se usa donde
/// <paramref name="isSupported"/> lo dice (Windows).
/// </summary>
public sealed class WeekPlanService(DBManager db, TimeProvider time, bool isSupported)
{
    public bool IsSupported => isSupported;

    public DateTime Today => time.GetLocalNow().Date;

    /// <summary>Último día que se puede planificar: el domingo de la semana que viene.</summary>
    public DateTime LastDay => DBManager.WeekStartOf(Today).AddDays(13);

    /// <summary>
    /// Dos consultas en paralelo. Solo hace falta otra si quedan bloques sin revisar de semanas anteriores.
    /// </summary>
    public async Task<WeekPlan> LoadAsync()
    {
        var today = Today;
        var monday = DBManager.WeekStartOf(today);
        var zone = time.LocalTimeZone;
        var blocksTask = db.GetStudyBlocksAsync(monday, monday.AddDays(13), today);
        var studiedTask = db.GetStudiedSecondsByDayAndGoalAsync(monday, monday.AddDays(6), zone);
        await Task.WhenAll(blocksTask, studiedTask).ConfigureAwait(false);
        var blocks = await blocksTask.ConfigureAwait(false);
        var studied = await studiedTask.ConfigureAwait(false);
        // Vienen por día: el primero es el más antiguo.
        if (blocks.Count > 0 && blocks[0].Date < monday)
            foreach (var (key, seconds) in await db.GetStudiedSecondsByDayAndGoalAsync(blocks[0].Date, monday.AddDays(-1), zone).ConfigureAwait(false))
                studied[key] = seconds;

        var progress = Fill(blocks, studied);
        return new WeekPlan(today,
            progress.Where(p => p.Block.Date >= monday).ToList(),
            studied.Where(s => s.Key.Day >= monday).GroupBy(s => s.Key.Day).ToDictionary(g => g.Key, g => g.Sum(s => s.Value)),
            progress.Where(p => IsUnreviewed(p) && !p.IsDone).ToList(),
            progress.Any(IsUnreviewed));

        bool IsUnreviewed(BlockProgress p) => p.Block.Date < today && !p.Block.IsReviewed;
    }

    /// <summary>
    /// Reparte lo estudiado de cada objetivo en un día entre sus bloques de ese día, en orden: el primero se llena antes de
    /// que cuente para el siguiente, así que ningún minuto cuenta dos veces.
    /// </summary>
    internal static IReadOnlyList<BlockProgress> Fill(IEnumerable<StudyBlock> blocks,
        IReadOnlyDictionary<(DateTime Day, string GoalId), int> studied)
    {
        var left = studied.ToDictionary(s => s.Key, s => s.Value);
        var result = new List<BlockProgress>();
        foreach (var block in blocks)
        {
            var key = (block.Date, block.GoalId);
            var seconds = Math.Min(left.GetValueOrDefault(key), block.Minutes * 60);
            if (seconds > 0) left[key] -= seconds;
            result.Add(new BlockProgress(block, seconds));
        }
        return result;
    }

    /// <summary>Añade un bloque. Devuelve falso si el día ya tiene <see cref="StudyBlock.MaxPerDay"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">El día ya pasó o los minutos no están entre 1 y <see cref="StudyBlock.MaxMinutes"/>.</exception>
    public async Task<bool> AddAsync(string goalId, DateTime day, int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(day, Today);
        EnsureMinutes(minutes);
        if (await db.CountStudyBlocksAsync(day).ConfigureAwait(false) >= StudyBlock.MaxPerDay) return false;
        await db.AddStudyBlockAsync(new StudyBlock
        {
            GoalId = goalId, Date = day, Minutes = minutes, CreatedAtUtc = time.GetUtcNow().UtcDateTime
        }).ConfigureAwait(false);
        return true;
    }

    public Task SetMinutesAsync(string id, int minutes)
    {
        EnsureMinutes(minutes);
        return db.SetStudyBlockMinutesAsync(id, minutes);
    }

    /// <summary>Pasa a otro día lo que falta de los bloques. Lo ya estudiado se queda en su día.</summary>
    public Task MoveAsync(IEnumerable<BlockProgress> blocks, DateTime day) =>
        db.MoveStudyBlocksAsync(blocks.Select(b => (b.Block.Id, b.StudiedMinutes)).ToList(), day, time.GetUtcNow().UtcDateTime);

    public Task RemoveAsync(IEnumerable<BlockProgress> blocks) =>
        db.DeleteStudyBlocksAsync(blocks.Select(b => b.Block.Id).ToList());

    /// <summary>Los bloques de días pasados no se volverán a ofrecer.</summary>
    public Task MarkPastReviewedAsync(DateTime today) => db.MarkPastStudyBlocksReviewedAsync(today);

    /// <summary>Primera tarea sin hacer del objetivo, o nulo.</summary>
    public async Task<string?> GetNextTaskAsync(string goalId) =>
        (await db.GetOpenSessionTasksAsync(goalId).ConfigureAwait(false)).FirstOrDefault(t => !t.IsDone)?.Title;

    private static void EnsureMinutes(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, StudyBlock.MaxMinutes);
    }
}
