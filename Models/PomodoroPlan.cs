namespace StudyFlow.Models;

public enum SessionMode
{
    Libre = 0,
    Pomodoro = 1
}

public enum PomodoroPhase
{
    Estudio,
    Descanso
}

/// <summary>Fase actual de una sesión Pomodoro, calculada a partir del tiempo de cronómetro.</summary>
/// <param name="Block">Número del ciclo actual (estudio + descanso), desde 1.</param>
/// <param name="CompletedBlocks">Bloques de estudio terminados.</param>
/// <param name="Remaining">Tiempo que falta para cambiar de fase.</param>
/// <param name="Studied">Tiempo de cronómetro que cae dentro de los bloques de estudio.</param>
public readonly record struct PomodoroPosition(PomodoroPhase Phase, int Block, int CompletedBlocks, TimeSpan Remaining, TimeSpan Studied);

/// <summary>Cambio de fase previsto, en tiempo de cronómetro.</summary>
/// <param name="Block">Ciclo de la fase que termina.</param>
public readonly record struct PomodoroTransition(TimeSpan At, PomodoroPhase EndingPhase, int Block);

/// <summary>
/// Bloques de estudio y descanso que se alternan sin parar sobre el tiempo de cronómetro: las pausas detienen
/// las dos fases. Como la fase se deduce del tiempo transcurrido, se recupera igual al reabrir la app.
/// </summary>
public sealed record PomodoroPlan(int StudyMinutes, int BreakMinutes)
{
    public const int DefaultStudyMinutes = 25;
    public const int DefaultBreakMinutes = 5;
    public const int MaxStudyMinutes = 180;
    public const int MaxBreakMinutes = 60;

    public static PomodoroPlan Default { get; } = new(DefaultStudyMinutes, DefaultBreakMinutes);

    public static bool IsValid(int studyMinutes, int breakMinutes) =>
        studyMinutes is >= 1 and <= MaxStudyMinutes && breakMinutes is >= 1 and <= MaxBreakMinutes;

    public TimeSpan Study => TimeSpan.FromMinutes(StudyMinutes);
    public TimeSpan Break => TimeSpan.FromMinutes(BreakMinutes);
    private TimeSpan Cycle => Study + Break;

    public PomodoroPosition GetPosition(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var cycles = elapsed.Ticks / Cycle.Ticks;
        var inCycle = TimeSpan.FromTicks(elapsed.Ticks % Cycle.Ticks);
        var studying = inCycle < Study;
        var studied = TimeSpan.FromTicks(Study.Ticks * cycles) + (studying ? inCycle : Study);
        return new PomodoroPosition(
            studying ? PomodoroPhase.Estudio : PomodoroPhase.Descanso,
            (int)cycles + 1,
            (int)cycles + (studying ? 0 : 1),
            (studying ? Study : Cycle) - inCycle,
            studied);
    }

    /// <summary>Los próximos <paramref name="count"/> cambios de fase a partir de <paramref name="elapsed"/>.</summary>
    public IEnumerable<PomodoroTransition> GetUpcomingTransitions(TimeSpan elapsed, int count)
    {
        var position = GetPosition(elapsed);
        var at = (elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed) + position.Remaining;
        var phase = position.Phase;
        var block = position.Block;
        for (var i = 0; i < count; i++)
        {
            yield return new PomodoroTransition(at, phase, block);
            if (phase == PomodoroPhase.Estudio)
            {
                phase = PomodoroPhase.Descanso;
                at += Break;
            }
            else
            {
                phase = PomodoroPhase.Estudio;
                block++;
                at += Study;
            }
        }
    }
}
