namespace StudyFlow.Api.Options;

/// <summary>Límites de los retos cooperativos (sección <c>Challenges</c>).</summary>
public sealed class ChallengesOptions
{
    public const string SectionName = "Challenges";

    /// <summary>Participantes por reto, incluido el organizador y contando las invitaciones pendientes.</summary>
    public int MaxParticipants { get; set; } = 6;

    /// <summary>Retos no terminados (<c>pending</c>, <c>active</c>, <c>grading</c>) por cuenta, incluidos los aceptados.</summary>
    public int MaxOpenChallengesPerAccount { get; set; } = 3;

    public int MinGoalMinutes { get; set; } = 15;

    public int MaxGoalMinutes { get; set; } = 3000;

    /// <summary>Caracteres (grafemas) del título.</summary>
    public int TitleMaxLength { get; set; } = 60;

    /// <summary>La fecha de inicio debe estar entre mañana y hoy + este número de días (en la zona del reto).</summary>
    public int MaxStartDaysAhead { get; set; } = 30;

    /// <summary>Horas tras el fin durante las que se aceptan contribuciones (resultado provisional).</summary>
    public int SubmissionWindowHours { get; set; } = 48;

    /// <summary>Sesiones por envío de contribuciones (por dispositivo).</summary>
    public int MaxSessionsPerSubmission { get; set; } = 500;

    /// <summary>Retos terminados (incluidos cancelados) que devuelve <c>GET /challenges</c>.</summary>
    public int RecentFinished { get; set; } = 20;
}
