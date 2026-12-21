namespace StudyFlow.Api.Contracts;

// Contrato v1: privacidad, bloqueos, reportes y eliminación de cuenta. JSON camelCase.
// Las propiedades de entrada son anulables para poder validar cuerpos incompletos con 400.

/// <summary>Los dos campos <c>autoShare*</c> son preferencias de la app (etapa 3), apagadas por defecto.</summary>
public sealed record PrivacyResponse(bool AcceptsFriendRequests, bool AutoShareAchievements, bool AutoShareWeeklyGoals);

/// <summary><c>acceptsFriendRequests</c> es obligatorio; los <c>autoShare*</c> son opcionales (<c>null</c> = sin cambio).</summary>
public sealed record UpdatePrivacyRequest(bool? AcceptsFriendRequests, bool? AutoShareAchievements = null, bool? AutoShareWeeklyGoals = null);

public sealed record DeleteAccountRequest(string? Password);

/// <summary>Cuenta bloqueada por la cuenta autenticada.</summary>
public sealed record BlockedItem(Guid AccountId, string DisplayName, DateTime BlockedAtUtc);

public sealed record BlocksResponse(IReadOnlyList<BlockedItem> Blocked);

/// <summary><c>reason</c>: <c>spam</c>, <c>harassment</c>, <c>inappropriate_name</c>, <c>impersonation</c> u <c>other</c>.</summary>
public sealed record CreateReportRequest(Guid? AccountId, string? Reason, string? Comment);
