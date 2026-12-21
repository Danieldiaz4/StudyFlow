namespace StudyFlow.Api.Data;

/// <summary>
/// Sala de estudio con Pomodoro compartido (etapa 5). El plan de bloques se fija al crearla y no cambia. La fase se
/// deriva del plan, de los tramos en marcha (<see cref="StudyRoomRun"/>) y de la hora del servidor; el fin por plan
/// cumplido o por caducidad se consolida de forma perezosa al leer o escribir (sin tareas en segundo plano).
/// </summary>
public sealed class StudyRoom
{
    public const int CodeHashLength = 32;

    public const int EndReasonMaxLength = 32;

    public Guid Id { get; set; }

    /// <summary>Organizador; <c>null</c> si borró su cuenta (FK sin cascada).</summary>
    public Guid? OrganizerId { get; set; }

    public AppUser? Organizer { get; set; }

    public int StudyMinutes { get; set; }

    public int BreakMinutes { get; set; }

    /// <summary>Bloques de estudio (sin descanso tras el último).</summary>
    public int Blocks { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    /// <summary>Instante exacto del fin (no el de la consulta que lo detectó).</summary>
    public DateTime? EndedAtUtc { get; set; }

    /// <summary>Uno de <c>RoomEndReasons</c>.</summary>
    public string? EndReason { get; set; }

    /// <summary>SHA-256 del código normalizado; <c>null</c> al terminar la sala (libera el índice único).</summary>
    public byte[]? CodeHash { get; set; }

    public DateTime CodeExpiresAtUtc { get; set; }
}

/// <summary>Tramo en marcha <c>[StartUtc, EndUtc)</c> de una sala. Como máximo uno abierto (índice único filtrado).</summary>
public sealed class StudyRoomRun
{
    public Guid RoomId { get; set; }

    public StudyRoom? Room { get; set; }

    /// <summary>Orden del tramo (0, 1, 2…).</summary>
    public int Index { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime? EndUtc { get; set; }
}

/// <summary>
/// Persona en una sala. «Dentro» significa <see cref="LeftAtUtc"/> nulo y <see cref="Removed"/> falso. Al borrar la
/// cuenta, sus filas se borran.
/// </summary>
public sealed class StudyRoomParticipant
{
    public Guid RoomId { get; set; }

    public StudyRoom? Room { get; set; }

    public Guid AccountId { get; set; }

    public AppUser? Account { get; set; }

    public string DisplayNameSnapshot { get; set; } = string.Empty;

    /// <summary>Última entrada (se renueva al volver a unirse tras salir).</summary>
    public DateTime JoinedAtUtc { get; set; }

    public DateTime? LeftAtUtc { get; set; }

    /// <summary>Expulsada por el organizador: no puede volver a unirse.</summary>
    public bool Removed { get; set; }

    /// <summary>Último latido de presencia.</summary>
    public DateTime? LastSeenUtc { get; set; }
}
