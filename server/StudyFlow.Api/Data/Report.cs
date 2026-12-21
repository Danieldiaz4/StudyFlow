namespace StudyFlow.Api.Data;

/// <summary>
/// Reporte de una cuenta sobre otra. Se atiende a mano (ver <c>docs/procedimiento-reportes.md</c>).
/// Al borrar cualquiera de las dos cuentas el reporte se conserva anonimizado: su FK pasa a <c>null</c>
/// (la FK es <c>Restrict</c>; lo hace <c>IFriendsService.DeleteSocialDataAsync</c>) y queda la instantánea
/// <see cref="ReportedDisplayName"/> tomada al crearlo.
/// </summary>
public sealed class Report
{
    public const int ReasonMaxLength = 32;
    public const int CommentMaxLength = 500;
    public const int StatusMaxLength = 16;
    public const int ResolutionNoteMaxLength = 1000;

    public Guid Id { get; set; }

    public Guid? ReporterId { get; set; }

    public AppUser? Reporter { get; set; }

    public Guid? ReportedId { get; set; }

    public AppUser? Reported { get; set; }

    /// <summary>Nombre visible del reportado en el momento del reporte.</summary>
    public string ReportedDisplayName { get; set; } = string.Empty;

    /// <summary>Uno de <see cref="ReportReasons"/>.</summary>
    public string Reason { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary><see cref="ReportStatus.Open"/> o <see cref="ReportStatus.Resolved"/>.</summary>
    public string Status { get; set; } = ReportStatus.Open;

    public DateTime? ResolvedAtUtc { get; set; }

    public string? ResolutionNote { get; set; }
}

/// <summary>Estados de un reporte (texto guardado en <c>Reports.Status</c>).</summary>
public static class ReportStatus
{
    public const string Open = "open";
    public const string Resolved = "resolved";
}

/// <summary>Motivos admitidos (lista cerrada; texto guardado en <c>Reports.Reason</c> y usado en el JSON).</summary>
public static class ReportReasons
{
    public const string Spam = "spam";
    public const string Harassment = "harassment";
    public const string InappropriateName = "inappropriate_name";
    public const string Impersonation = "impersonation";
    public const string Other = "other";

    public static IReadOnlyList<string> All { get; } = [Spam, Harassment, InappropriateName, Impersonation, Other];
}
