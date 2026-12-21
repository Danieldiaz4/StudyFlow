using System.Globalization;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Validation;

/// <summary>
/// Validación de la entrada de publicaciones, vitrina y actividad. El catálogo de logros no se comprueba aquí: un Id
/// bien formado pero desconocido responde 400 <c>invalid_achievement</c> (lo decide el endpoint con
/// <see cref="AchievementIds"/>), no <c>validation_failed</c>.
/// </summary>
public static class SharingValidator
{
    public const int MinGoalMinutes = 1;
    public const int MaxGoalMinutes = 10_080;
    public const int DefaultFeedLimit = 20;
    public const int MaxFeedLimit = 50;

    /// <summary>Fecha mínima de <c>occurredAtUtc</c>.</summary>
    public static readonly DateTime MinOccurredAtUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Lunes de la semana que contiene <see cref="MinOccurredAtUtc"/>: el <c>weekStart</c> más antiguo admitido.</summary>
    public static readonly DateOnly MinWeekStart = new(2025, 12, 29);

    public static NewPost? ValidateNewPost(CreatePostRequest request, DateTime nowUtc, ValidationErrors errors)
    {
        if (request.Id is null || request.Id == Guid.Empty)
        {
            errors.Add("id", "El identificador de la publicación es obligatorio.");
        }

        var kind = SharingNames.ParseKind(request.Kind?.Trim());
        if (kind is null)
        {
            errors.Add("kind", $"El tipo no es válido. Valores admitidos: {PostKinds.Achievement}, {PostKinds.WeeklyGoal}.");
        }

        var occurredAt = ValidateOccurredAt(request.OccurredAtUtc, nowUtc, errors);

        string? achievementId = null;
        DateOnly? weekStart = null;
        int? goalMinutes = null;
        if (kind == SharedPostKind.Achievement)
        {
            achievementId = RequireAchievementId(request.AchievementId, "achievementId", errors);
            RequireAbsent(request.WeekStart is not null, "weekStart", errors);
            RequireAbsent(request.GoalMinutes is not null, "goalMinutes", errors);
        }
        else if (kind == SharedPostKind.WeeklyGoal)
        {
            RequireAbsent(request.AchievementId is not null, "achievementId", errors);
            weekStart = ValidateWeekStart(request.WeekStart, nowUtc, errors);
            goalMinutes = ValidateGoalMinutes(request.GoalMinutes, errors);
        }

        if (!errors.IsValid || kind is null || occurredAt is null)
        {
            return null;
        }

        return new NewPost(request.Id!.Value, kind.Value, achievementId, weekStart, goalMinutes, occurredAt.Value);
    }

    /// <summary>Filtro opcional <c>?kind=</c> de <c>GET /me/posts</c>; vacío = sin filtro.</summary>
    public static SharedPostKind? NormalizeKindFilter(string? raw, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var kind = SharingNames.ParseKind(raw.Trim());
        if (kind is null)
        {
            errors.Add("kind", $"El tipo no es válido. Valores admitidos: {PostKinds.Achievement}, {PostKinds.WeeklyGoal}.");
        }

        return kind;
    }

    /// <summary>
    /// Lista de la vitrina: obligatoria (vacía para vaciarla), como mucho <see cref="ShowcaseItem.MaxItems"/>, sin
    /// vacíos ni repetidos. Los Id se recortan.
    /// </summary>
    public static IReadOnlyList<string>? ValidateShowcase(UpdateShowcaseRequest request, ValidationErrors errors)
    {
        if (request.AchievementIds is null)
        {
            errors.Add("achievementIds", "La lista de logros es obligatoria (vacía para quitar la vitrina).");
            return null;
        }

        if (request.AchievementIds.Count > ShowcaseItem.MaxItems)
        {
            errors.Add("achievementIds", $"La vitrina admite como mucho {ShowcaseItem.MaxItems} logros.");
            return null;
        }

        var ids = new List<string>(request.AchievementIds.Count);
        foreach (var raw in request.AchievementIds)
        {
            var id = RequireAchievementId(raw, "achievementIds", errors);
            if (id is null)
            {
                return null;
            }

            if (ids.Contains(id, StringComparer.Ordinal))
            {
                errors.Add("achievementIds", "La vitrina no admite logros repetidos.");
                return null;
            }

            ids.Add(id);
        }

        return ids;
    }

    /// <summary><c>?limit=</c> de la actividad: entero entre 1 y <see cref="MaxFeedLimit"/>; ausente = <see cref="DefaultFeedLimit"/>.</summary>
    public static int ValidateFeedLimit(string? raw, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultFeedLimit;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
            || limit is < 1 or > MaxFeedLimit)
        {
            errors.Add("limit", $"El límite debe ser un entero entre 1 y {MaxFeedLimit}.");
            return DefaultFeedLimit;
        }

        return limit;
    }

    private static DateTime? ValidateOccurredAt(DateTime? raw, DateTime nowUtc, ValidationErrors errors)
    {
        if (raw is null)
        {
            errors.Add("occurredAtUtc", "La fecha es obligatoria.");
            return null;
        }

        // Sin zona se interpreta como UTC (el contrato exige UTC).
        var value = raw.Value.Kind switch
        {
            DateTimeKind.Utc => raw.Value,
            DateTimeKind.Local => raw.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(raw.Value, DateTimeKind.Utc)
        };

        if (value < MinOccurredAtUtc)
        {
            errors.Add("occurredAtUtc", "La fecha no puede ser anterior al 1 de enero de 2026.");
            return null;
        }

        // Reloj del dispositivo adelantado: se recorta a la hora del servidor en vez de rechazar (la cola sin conexión
        // descartaría la publicación en silencio).
        return value > nowUtc ? nowUtc : value;
    }

    /// <summary>
    /// Lunes en formato <c>yyyy-MM-dd</c>, no anterior a <see cref="MinWeekStart"/> ni posterior a mañana (UTC): el
    /// lunes local puede ir un día por delante de la fecha UTC.
    /// </summary>
    private static DateOnly? ValidateWeekStart(string? raw, DateTime nowUtc, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            errors.Add("weekStart", "La semana es obligatoria.");
            return null;
        }

        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var week))
        {
            errors.Add("weekStart", "La semana debe tener el formato yyyy-MM-dd.");
            return null;
        }

        if (week.DayOfWeek != DayOfWeek.Monday)
        {
            errors.Add("weekStart", "La semana debe empezar en lunes.");
            return null;
        }

        if (week < MinWeekStart || week > DateOnly.FromDateTime(nowUtc).AddDays(1))
        {
            errors.Add("weekStart", "La semana no es válida.");
            return null;
        }

        return week;
    }

    private static int? ValidateGoalMinutes(int? raw, ValidationErrors errors)
    {
        if (raw is null or < MinGoalMinutes or > MaxGoalMinutes)
        {
            errors.Add("goalMinutes", $"Los minutos de la meta deben estar entre {MinGoalMinutes} y {MaxGoalMinutes}.");
            return null;
        }

        return raw;
    }

    private static string? RequireAchievementId(string? raw, string field, ValidationErrors errors)
    {
        var id = raw?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            errors.Add(field, "El identificador del logro es obligatorio.");
            return null;
        }

        if (id.Length > SharedPost.AchievementIdMaxLength)
        {
            errors.Add(field, $"El identificador del logro no puede superar {SharedPost.AchievementIdMaxLength} caracteres.");
            return null;
        }

        return id;
    }

    private static void RequireAbsent(bool present, string field, ValidationErrors errors)
    {
        if (present)
        {
            errors.Add(field, "Este campo no corresponde al tipo de publicación.");
        }
    }
}
