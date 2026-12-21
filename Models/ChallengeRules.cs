using System.Globalization;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary>Nombres de campo de los errores de validación de retos (los mismos que usa la API en <c>errors</c>).</summary>
public static class ChallengeFields
{
    public const string Title = "title";
    public const string StartDate = "startDate";
    public const string GoalMinutes = "goalMinutes";
    public const string InviteeIds = "inviteeIds";
    public const string AccountIds = "accountIds";
    public const string TimeZoneId = "timeZoneId";
}

/// <summary>Reglas del contrato de retos (etapa 4), comprobadas en local antes de llamar al servidor.</summary>
public static class ChallengeRules
{
    public const int TitleMaxLength = 60;
    public const int GoalMinutesMin = 15;
    public const int GoalMinutesMax = 3000;
    /// <summary>La fecha de inicio más cercana es mañana.</summary>
    public const int StartDateMinDaysAhead = 1;
    /// <summary>La fecha de inicio más lejana es dentro de 30 días.</summary>
    public const int StartDateMaxDaysAhead = 30;
    /// <summary>Duración nominal del reto en días (con cambio de hora puede durar 167 o 169 h).</summary>
    public const int DurationDays = 7;
    /// <summary>Participantes como máximo, organizador e invitaciones pendientes incluidos.</summary>
    public const int MaxParticipants = 6;
    /// <summary>Invitados como máximo al crear (el organizador ocupa una plaza).</summary>
    public const int MaxInvitees = MaxParticipants - 1;
    /// <summary>Retos no terminados (<c>pending</c>, <c>active</c>, <c>grading</c>) por cuenta, aceptados incluidos.</summary>
    public const int MaxUnfinishedChallenges = 3;
    /// <summary>Sesiones como máximo en un envío de contribuciones.</summary>
    public const int MaxContributionSessions = 500;
    /// <summary>Duración máxima de una sesión enviada (24 h).</summary>
    public const int MaxContributionSessionSeconds = 86_400;
    /// <summary>Margen que admite el servidor para sesiones que empiezan en el futuro (reloj del dispositivo adelantado).</summary>
    public static readonly TimeSpan ContributionFutureTolerance = TimeSpan.FromMinutes(5);

    /// <summary>Quita los espacios de los extremos; null pasa a vacío.</summary>
    public static string NormalizeTitle(string? title) => title?.Trim() ?? string.Empty;

    /// <summary>Mensaje de error o null. Espera el título ya normalizado (<see cref="NormalizeTitle"/>).</summary>
    public static string? ValidateTitle(string normalizedTitle)
    {
        if (string.IsNullOrWhiteSpace(normalizedTitle)) return AppResources.ChallengeRules_TitleRequired;
        // Se cuentan grafemas, como el servidor (un emoji compuesto es un solo carácter).
        if (new StringInfo(normalizedTitle).LengthInTextElements > TitleMaxLength) return string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeRules_TitleTooLong, TitleMaxLength);
        return null;
    }

    /// <summary>Mensaje de error o null.</summary>
    public static string? ValidateGoalMinutes(int goalMinutes) =>
        goalMinutes is < GoalMinutesMin or > GoalMinutesMax
            ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeRules_GoalOutOfRange, GoalMinutesMin, GoalMinutesMax)
            : null;

    /// <summary>Fechas de inicio admitidas a partir del día de hoy en la zona del reto.</summary>
    public static ChallengeStartDateRange GetStartDateRange(DateOnly today) =>
        new(today.AddDays(StartDateMinDaysAhead), today.AddDays(StartDateMaxDaysAhead));

    /// <summary>Mensaje de error o null. <paramref name="today"/> es la fecha actual en la zona del reto.</summary>
    public static string? ValidateStartDate(DateOnly startDate, DateOnly today)
    {
        var range = GetStartDateRange(today);
        if (startDate < range.Earliest) return AppResources.ChallengeRules_StartTooSoon;
        if (startDate > range.Latest) return string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeRules_StartTooLate, StartDateMaxDaysAhead);
        return null;
    }

    /// <summary>Mensaje de error o null. Admite una lista vacía (se puede invitar después, antes del inicio).</summary>
    public static string? ValidateInvitees(IReadOnlyCollection<Guid> inviteeIds)
    {
        ArgumentNullException.ThrowIfNull(inviteeIds);
        if (inviteeIds.Any(id => id == Guid.Empty)) return AppResources.ChallengeRules_InvalidInvitee;
        if (inviteeIds.Distinct().Count() > MaxInvitees) return string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeRules_MaxInvitees, MaxInvitees);
        return null;
    }

    /// <summary>Mensaje de error o null para una invitación posterior a la creación (al menos una cuenta).</summary>
    public static string? ValidateNewInvitations(IReadOnlyCollection<Guid> accountIds)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (accountIds.Count == 0) return AppResources.ChallengeRules_NoInvitees;
        return ValidateInvitees(accountIds);
    }
}
