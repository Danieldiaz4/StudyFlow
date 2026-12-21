namespace StudyFlow.Api.Tests;

// Réplicas de los contratos de retos cooperativos (etapa 4). Las fechas se leen como DateTimeOffset
// para comparar siempre en UTC; <c>startDate</c> como DateOnly.

public sealed record ChallengeParticipantDto(
    Guid? AccountId,
    string DisplayName,
    string State,
    int? GoalMinutes,
    int CountedSeconds,
    bool Met,
    bool IsOrganizer,
    bool IsMe);

public sealed record ChallengeDto(
    Guid Id,
    string Title,
    string Status,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateTimeOffset SubmissionClosesUtc,
    string TimeZoneId,
    string MyState,
    int? MyGoalMinutes,
    int MySeconds,
    int ActiveCount,
    int MetCount,
    bool IsOrganizer,
    string OrganizerName,
    bool EarnedBadge,
    DateOnly StartDate,
    string? CancelReason,
    bool IsProvisional,
    List<ChallengeParticipantDto> Participants);

public sealed record ChallengeSummaryDto(
    Guid Id,
    string Title,
    string Status,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateTimeOffset SubmissionClosesUtc,
    string TimeZoneId,
    string MyState,
    int? MyGoalMinutes,
    int MySeconds,
    int ActiveCount,
    int MetCount,
    bool IsOrganizer,
    string OrganizerName,
    bool EarnedBadge);

public sealed record ChallengesDto(List<ChallengeSummaryDto> Items);

public sealed record ChallengeContributionsDto(int CountedSeconds);
