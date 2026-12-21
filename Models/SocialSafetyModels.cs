using System.Globalization;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary>Motivo de un reporte (lista cerrada del contrato de <c>POST /reports</c>).</summary>
public enum ReportReason
{
    Spam,
    Harassment,
    /// <summary>Nombre visible inapropiado.</summary>
    InappropriateName,
    /// <summary>Suplantación de identidad.</summary>
    Impersonation,
    /// <summary>Otro motivo: exige comentario.</summary>
    Other
}

/// <summary>Ajustes de privacidad de la cuenta vigente (fuente de verdad: el servidor).</summary>
/// <param name="AcceptsFriendRequests">false: el código de invitación no admite canjes (no se borra).</param>
/// <param name="AutoShareAchievements">Compartir automáticamente los logros nuevos (solo en el momento del desbloqueo).</param>
/// <param name="AutoShareWeeklyGoals">Compartir automáticamente la meta semanal global al cumplirla.</param>
public sealed record PrivacySettings(bool AcceptsFriendRequests, bool AutoShareAchievements = false,
    bool AutoShareWeeklyGoals = false);

/// <summary>Reglas de bloqueos y reportes, comprobadas en local antes de llamar al servidor.</summary>
public static class ReportRules
{
    /// <summary>Máximo de cuentas bloqueadas por cuenta (el servidor responde <c>block_limit_reached</c>).</summary>
    public const int BlockLimit = 500;

    public const int CommentMaxLength = 500;

    /// <summary>Valor del contrato HTTP para el motivo.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Si el valor no está definido en <see cref="ReportReason"/>.</exception>
    public static string ToApiValue(ReportReason reason) => reason switch
    {
        ReportReason.Spam => "spam",
        ReportReason.Harassment => "harassment",
        ReportReason.InappropriateName => "inappropriate_name",
        ReportReason.Impersonation => "impersonation",
        ReportReason.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Motivo de reporte desconocido.")
    };

    /// <summary>Quita los espacios de los extremos; vacío o solo espacios → null.</summary>
    public static string? NormalizeComment(string? comment) =>
        string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();

    /// <summary>Mensaje de error o null. Espera el comentario ya normalizado.</summary>
    public static string? ValidateComment(ReportReason reason, string? normalizedComment)
    {
        if (reason == ReportReason.Other && normalizedComment is null) return AppResources.SocialSafety_CommentRequired;
        if (normalizedComment is { Length: > CommentMaxLength })
            return string.Format(CultureInfo.CurrentCulture, AppResources.SocialSafety_CommentTooLong, CommentMaxLength);
        return null;
    }
}
