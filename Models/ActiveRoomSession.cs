using SQLite;

namespace StudyFlow.Models;

/// <summary>
/// Sala de estudio en la que participa la persona (fila única como máximo). Permite seguir contando el estudio
/// personal sin conexión o con la app cerrada; al salir o terminar la sala se convierte en un
/// <see cref="StudySession"/> y se borra. Ligada a la cuenta: no viaja en las copias de seguridad.
/// Las columnas <c>*Json</c> son texto opaco: las serializa y deserializa la capa de servicios.
/// </summary>
[Table(nameof(ActiveRoomSession))]
public sealed class ActiveRoomSession
{
    /// <summary>Id de la sala (GUID en texto).</summary>
    [PrimaryKey, MaxLength(36)]
    public string RoomId { get; set; } = string.Empty;

    /// <summary>Cuenta que se unió a la sala.</summary>
    [MaxLength(36)]
    public string AccountId { get; set; } = string.Empty;

    /// <summary>Objetivo local al que se apunta el estudio (<see cref="StudyGoal.Id"/>).</summary>
    [MaxLength(36)]
    public string GoalId { get; set; } = string.Empty;

    private DateTime _joinedAtUtc;
    public DateTime JoinedAtUtc
    {
        get => _joinedAtUtc;
        set => _joinedAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    /// <summary>Mis intervalos de pertenencia a la sala: <c>[{startUtc, endUtc?}]</c>.</summary>
    public string MembershipJson { get; set; } = "[]";

    /// <summary>Plan de la sala.</summary>
    public string RoomPlanJson { get; set; } = string.Empty;

    /// <summary>Última línea de tiempo (tramos) conocida de la sala.</summary>
    public string RunsJson { get; set; } = "[]";

    private DateTime? _roomEndedAtUtc;
    /// <summary>Hora (UTC) en que terminó la sala, si terminó antes de que la persona saliera.</summary>
    public DateTime? RoomEndedAtUtc
    {
        get => _roomEndedAtUtc;
        set => _roomEndedAtUtc = value is { } date ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null;
    }

    private DateTime _updatedAtUtc;
    public DateTime UpdatedAtUtc
    {
        get => _updatedAtUtc;
        set => _updatedAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
