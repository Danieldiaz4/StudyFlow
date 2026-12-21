namespace StudyFlow.Api.Data;

/// <summary>
/// Reto cooperativo de una semana (etapa 4). El periodo lo calcula el servidor al crearlo y no cambia. El estado
/// (<c>pending</c>, <c>active</c>, <c>grading</c>…) se deriva de la hora del servidor; solo se guardan la cancelación,
/// la comprobación del inicio y la consolidación, de forma perezosa (sin tareas en segundo plano).
/// </summary>
public sealed class Challenge
{
    /// <summary>Tope defensivo de almacenamiento del título (unidades UTF-16); el límite real son 60 caracteres.</summary>
    public const int TitleMaxStorageLength = 256;

    public const int TimeZoneIdMaxLength = 64;

    public const int CancelReasonMaxLength = 32;

    public Guid Id { get; set; }

    /// <summary>Organizador; <c>null</c> si borró su cuenta (FK sin cascada).</summary>
    public Guid? OrganizerId { get; set; }

    public AppUser? Organizer { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>Fecha local de inicio en <see cref="TimeZoneId"/>.</summary>
    public DateOnly StartDate { get; set; }

    /// <summary>Zona IANA del dispositivo del organizador al crearlo.</summary>
    public string TimeZoneId { get; set; } = string.Empty;

    /// <summary>00:00 local de <see cref="StartDate"/>.</summary>
    public DateTime StartUtc { get; set; }

    /// <summary>00:00 local de <see cref="StartDate"/> + 7 días.</summary>
    public DateTime EndUtc { get; set; }

    /// <summary><see cref="EndUtc"/> + la ventana de envío (48 h).</summary>
    public DateTime SubmissionClosesUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? CancelledAtUtc { get; set; }

    /// <summary>Uno de <c>ChallengeCancelReasons</c>.</summary>
    public string? CancelReason { get; set; }

    /// <summary>
    /// <c>true</c> cuando ya se comprobó, tras <see cref="StartUtc"/>, que había al menos 2 participantes activos.
    /// Evita que una baja posterior por borrado de cuenta (que elimina la fila) cambie ese resultado.
    /// </summary>
    public bool StartSettled { get; set; }

    public DateTime? ConsolidatedAtUtc { get; set; }

    /// <summary>Resultado consolidado; <c>null</c> hasta consolidar.</summary>
    public bool? Succeeded { get; set; }
}

/// <summary>Estado de una persona en un reto (valores persistidos).</summary>
public enum ChallengeParticipantState : byte
{
    Invited = 1,
    Active = 2,
    Declined = 3,
    Left = 4,
    Revoked = 5
}

/// <summary>
/// Invitación o participación en un reto. Una fila por cuenta y reto (índice único filtrado a cuentas no nulas). En
/// los retos consolidados, al borrar la cuenta se conserva la fila con <see cref="AccountId"/> nulo y la instantánea
/// del nombre visible.
/// </summary>
public sealed class ChallengeParticipant
{
    public Guid ChallengeId { get; set; }

    public Challenge? Challenge { get; set; }

    public Guid Id { get; set; }

    public Guid? AccountId { get; set; }

    public AppUser? Account { get; set; }

    /// <summary>Nombre visible al invitar; se refresca al consolidar y al borrar la cuenta.</summary>
    public string DisplayNameSnapshot { get; set; } = string.Empty;

    /// <summary>Si es la fila del organizador (se conserva aunque la cuenta se borre).</summary>
    public bool IsOrganizer { get; set; }

    public ChallengeParticipantState State { get; set; }

    public int? GoalMinutes { get; set; }

    public DateTime InvitedAtUtc { get; set; }

    public DateTime? JoinedAtUtc { get; set; }

    public DateTime? LeftAtUtc { get; set; }

    /// <summary>Segundos contados al consolidar.</summary>
    public int? FinalSeconds { get; set; }
}

/// <summary>
/// Sesión de estudio enviada por un dispositivo para un reto. La clave <c>(ChallengeId, UserId, SessionId)</c> hace
/// que la misma sesión llegada desde otro dispositivo se ignore. Nunca guarda títulos ni notas.
/// </summary>
public sealed class ChallengeContribution
{
    public Guid ChallengeId { get; set; }

    public Challenge? Challenge { get; set; }

    public Guid UserId { get; set; }

    public AppUser? User { get; set; }

    public Guid SessionId { get; set; }

    public Guid DeviceId { get; set; }

    public DateTime StartedAtUtc { get; set; }

    public int DurationSeconds { get; set; }

    /// <summary>Segundos de esta sesión dentro del periodo (prorrateo; sin descontar solapes con otras).</summary>
    public int CountedSeconds { get; set; }

    public DateTime ReceivedAtUtc { get; set; }
}
