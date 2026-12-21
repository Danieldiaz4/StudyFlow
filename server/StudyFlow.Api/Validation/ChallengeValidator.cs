using System.Globalization;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Validation;

/// <summary>Resultado de validar un reto nuevo: el reto o, si la zona no existe, <see cref="InvalidTimeZone"/>.</summary>
public sealed record CreateChallengeValidation(NewChallenge? Challenge, bool InvalidTimeZone);

/// <summary>
/// Validación de la entrada de retos. Una zona desconocida es 400 <c>invalid_time_zone</c> (no
/// <c>validation_failed</c>), y pasar del máximo de invitados es 409 <c>participant_limit</c>: ambos los decide el
/// endpoint o el servicio, no esta clase.
/// </summary>
public static class ChallengeValidator
{
    /// <summary>Margen para relojes de dispositivo adelantados en <c>startedAtUtc</c>.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public const int MaxSessionDurationSeconds = 86_400;

    public static CreateChallengeValidation ValidateCreate(
        CreateChallengeRequest request,
        Guid accountId,
        ChallengesOptions options,
        DateTime nowUtc,
        ValidationErrors errors)
    {
        var title = NormalizeTitle(request.Title, options, errors);
        var goal = ValidateGoal(request.GoalMinutes, options, errors);
        var startDate = ParseStartDate(request.StartDate, errors);
        var invitees = ValidateAccountIds(request.InviteeIds, accountId, "inviteeIds", allowEmpty: true, errors);

        var zoneId = request.TimeZoneId?.Trim();
        if (string.IsNullOrEmpty(zoneId))
        {
            errors.Add("timeZoneId", "La zona horaria es obligatoria.");
        }

        if (!errors.IsValid || title is null || goal is null || startDate is null || invitees is null || zoneId is null)
        {
            return new CreateChallengeValidation(null, InvalidTimeZone: false);
        }

        if (zoneId.Length > Challenge.TimeZoneIdMaxLength || !ChallengeMath.TryFindIanaTimeZone(zoneId, out var zone))
        {
            return new CreateChallengeValidation(null, InvalidTimeZone: true);
        }

        // Entre mañana y hoy + MaxStartDaysAhead en la zona del reto.
        var today = ChallengeMath.LocalDate(nowUtc, zone);
        if (startDate.Value <= today || startDate.Value > today.AddDays(options.MaxStartDaysAhead))
        {
            errors.Add("startDate",
                $"La fecha de inicio debe estar entre mañana y dentro de {options.MaxStartDaysAhead} días.");
            return new CreateChallengeValidation(null, InvalidTimeZone: false);
        }

        return new CreateChallengeValidation(
            new NewChallenge(title, startDate.Value, zoneId, zone, goal.Value, invitees),
            InvalidTimeZone: false);
    }

    /// <summary>Meta en minutos entre <c>MinGoalMinutes</c> y <c>MaxGoalMinutes</c> (15–3000).</summary>
    public static int? ValidateGoal(int? raw, ChallengesOptions options, ValidationErrors errors)
    {
        if (raw is not { } goal || goal < options.MinGoalMinutes || goal > options.MaxGoalMinutes)
        {
            errors.Add("goalMinutes",
                $"La meta debe estar entre {options.MinGoalMinutes} y {options.MaxGoalMinutes} minutos.");
            return null;
        }

        return goal;
    }

    /// <summary>
    /// Lista de cuentas: obligatoria, sin vacíos, sin repetidos y sin la propia cuenta. El tope de participantes no se
    /// comprueba aquí (409 <c>participant_limit</c>).
    /// </summary>
    public static IReadOnlyList<Guid>? ValidateAccountIds(
        IReadOnlyList<Guid>? raw, Guid accountId, string field, bool allowEmpty, ValidationErrors errors)
    {
        if (raw is null)
        {
            if (allowEmpty)
            {
                return [];
            }

            errors.Add(field, "La lista de cuentas es obligatoria.");
            return null;
        }

        if (raw.Count == 0 && !allowEmpty)
        {
            errors.Add(field, "Indica al menos una cuenta.");
            return null;
        }

        if (raw.Any(id => id == Guid.Empty))
        {
            errors.Add(field, "Los identificadores de cuenta no son válidos.");
            return null;
        }

        if (raw.Distinct().Count() != raw.Count)
        {
            errors.Add(field, "La lista no admite cuentas repetidas.");
            return null;
        }

        if (raw.Contains(accountId))
        {
            errors.Add(field, "No puedes invitarte a ti mismo.");
            return null;
        }

        return raw.ToList();
    }

    /// <summary>
    /// Sesiones de un envío: obligatorias (vacía = sin sesiones de ese dispositivo), como mucho
    /// <c>MaxSessionsPerSubmission</c>, con <c>sessionId</c> no vacío y sin repetir, <c>durationSeconds</c> 1–86 400 y
    /// <c>startedAtUtc</c> no posterior a ahora + 5 min. Las fechas sin zona se interpretan como UTC.
    /// </summary>
    public static IReadOnlyList<ChallengeSession>? ValidateContributions(
        ChallengeContributionsRequest request, ChallengesOptions options, DateTime nowUtc, ValidationErrors errors)
    {
        if (request.Sessions is null)
        {
            errors.Add("sessions", "La lista de sesiones es obligatoria (vacía si no hay ninguna).");
            return null;
        }

        if (request.Sessions.Count > options.MaxSessionsPerSubmission)
        {
            errors.Add("sessions", $"Se admiten como mucho {options.MaxSessionsPerSubmission} sesiones por envío.");
            return null;
        }

        var latestStart = nowUtc + MaxClockSkew;
        var seen = new HashSet<Guid>();
        var sessions = new List<ChallengeSession>(request.Sessions.Count);
        for (var i = 0; i < request.Sessions.Count; i++)
        {
            var field = $"sessions[{i}]";
            var raw = request.Sessions[i];
            if (raw?.SessionId is not { } sessionId || sessionId == Guid.Empty)
            {
                errors.Add(field + ".sessionId", "El identificador de la sesión es obligatorio.");
                return null;
            }

            if (!seen.Add(sessionId))
            {
                errors.Add(field + ".sessionId", "La lista no admite sesiones repetidas.");
                return null;
            }

            if (raw.DurationSeconds is not { } duration || duration is < 1 or > MaxSessionDurationSeconds)
            {
                errors.Add(field + ".durationSeconds",
                    $"La duración debe estar entre 1 y {MaxSessionDurationSeconds} segundos.");
                return null;
            }

            if (raw.StartedAtUtc is not { } startedRaw)
            {
                errors.Add(field + ".startedAtUtc", "La fecha de inicio de la sesión es obligatoria.");
                return null;
            }

            var started = startedRaw.Kind switch
            {
                DateTimeKind.Utc => startedRaw,
                DateTimeKind.Local => startedRaw.ToUniversalTime(),
                _ => DateTime.SpecifyKind(startedRaw, DateTimeKind.Utc)
            };
            if (started > latestStart)
            {
                errors.Add(field + ".startedAtUtc", "La sesión no puede empezar en el futuro.");
                return null;
            }

            sessions.Add(new ChallengeSession(sessionId, started, duration));
        }

        return sessions;
    }

    /// <summary>Recortado, sin caracteres de control, con algún carácter visible y de 1 a <c>TitleMaxLength</c> grafemas.</summary>
    private static string? NormalizeTitle(string? raw, ChallengesOptions options, ValidationErrors errors)
    {
        var title = raw?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            errors.Add("title", "El título es obligatorio.");
            return null;
        }

        if (title.Any(char.IsControl) || !InputValidator.IsWellFormedUtf16(title))
        {
            errors.Add("title", "El título contiene caracteres no permitidos.");
            return null;
        }

        if (!InputValidator.ContainsVisibleCharacter(title))
        {
            errors.Add("title", "El título debe contener al menos un carácter visible.");
            return null;
        }

        if (new StringInfo(title).LengthInTextElements > options.TitleMaxLength
            || title.Length > Challenge.TitleMaxStorageLength)
        {
            errors.Add("title", $"El título no puede superar {options.TitleMaxLength} caracteres.");
            return null;
        }

        return title;
    }

    private static DateOnly? ParseStartDate(string? raw, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            errors.Add("startDate", "La fecha de inicio es obligatoria.");
            return null;
        }

        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            errors.Add("startDate", "La fecha de inicio debe tener el formato yyyy-MM-dd.");
            return null;
        }

        return date;
    }
}
