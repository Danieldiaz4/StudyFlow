namespace StudyFlow.Api.Options;

/// <summary>Límites de las salas de estudio (sección <c>Rooms</c>).</summary>
public sealed class RoomsOptions
{
    public const string SectionName = "Rooms";

    public int MinStudyMinutes { get; set; } = 5;

    public int MaxStudyMinutes { get; set; } = 90;

    public int MinBreakMinutes { get; set; } = 1;

    public int MaxBreakMinutes { get; set; } = 30;

    public int MinBlocks { get; set; } = 1;

    public int MaxBlocks { get; set; } = 8;

    /// <summary>Duración máxima del plan: <c>blocks·study + (blocks−1)·break</c>.</summary>
    public int MaxPlanMinutes { get; set; } = 240;

    /// <summary>Participantes dentro necesarios para iniciar, incluido el organizador.</summary>
    public int MinParticipants { get; set; } = 2;

    /// <summary>Participantes dentro como máximo, incluido el organizador.</summary>
    public int MaxParticipants { get; set; } = 6;

    /// <summary>Salas abiertas (no terminadas) en las que una cuenta puede estar dentro a la vez.</summary>
    public int MaxOpenRoomsPerAccount { get; set; } = 1;

    /// <summary>
    /// Vigencia del código desde que se crea o regenera, sin pasar de creación + <see cref="LobbyLifetimeHours"/> +
    /// <see cref="MaxRoomLifetimeHours"/> (fin más tardío posible). Al terminar la sala deja de valer.
    /// </summary>
    public int CodeLifetimeHours { get; set; } = 24;

    /// <summary>Caducidad de una sala sin iniciar, desde su creación.</summary>
    public int LobbyLifetimeHours { get; set; } = 24;

    /// <summary>Caducidad de una sala en pausa, desde el inicio de la pausa.</summary>
    public int PausedTimeoutMinutes { get; set; } = 30;

    /// <summary>Caducidad de una sala en marcha o en pausa, desde su inicio (<c>StartedAtUtc</c>).</summary>
    public int MaxRoomLifetimeHours { get; set; } = 6;

    /// <summary>Se considera conectado a quien mandó un latido hace menos de esto.</summary>
    public int PresenceTimeoutSeconds { get; set; } = 30;

    /// <summary>Días durante los que una sala terminada se puede consultar antes del borrado perezoso.</summary>
    public int EndedRetentionDays { get; set; } = 7;
}
