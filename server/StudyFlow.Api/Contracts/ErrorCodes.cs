namespace StudyFlow.Api.Contracts;

/// <summary>Valores estables de la extensión <c>code</c> de ProblemDetails.</summary>
public static class ErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string EmailTaken = "email_taken";
    public const string InvalidCredentials = "invalid_credentials";
    public const string LockedOut = "locked_out";
    public const string InvalidRefreshToken = "invalid_refresh_token";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string PayloadTooLarge = "payload_too_large";
    public const string RateLimited = "rate_limited";
    public const string InternalError = "internal_error";

    // Invitaciones y amistades.
    public const string InvitationInvalid = "invitation_invalid";
    public const string OwnInvitation = "own_invitation";
    public const string AlreadyFriends = "already_friends";
    public const string RequestAlreadyPending = "request_already_pending";
    public const string FriendLimitReached = "friend_limit_reached";
    public const string RequestLimitReached = "request_limit_reached";
    public const string RequestNotFound = "request_not_found";

    // Bloqueos, reportes, privacidad y eliminación de cuenta.
    public const string InvalidPassword = "invalid_password";
    public const string AccountNotFound = "account_not_found";
    public const string BlockedByAccount = "blocked_by_account";
    public const string AccountBlocked = "account_blocked";
    public const string RequestsClosed = "requests_closed";
    public const string BlockLimitReached = "block_limit_reached";

    // Publicaciones, vitrina, actividad y reacciones.
    public const string Conflict = "conflict";
    public const string PostLimit = "post_limit";
    public const string InvalidAchievement = "invalid_achievement";
    public const string NotShared = "not_shared";
    public const string InvalidCursor = "invalid_cursor";
    public const string OwnPost = "own_post";
    public const string InvalidReaction = "invalid_reaction";

    // Retos cooperativos.
    public const string InvalidTimeZone = "invalid_time_zone";
    public const string NotFriends = "not_friends";
    public const string ChallengeLimit = "challenge_limit";
    public const string ParticipantLimit = "participant_limit";
    public const string ChallengeStarted = "challenge_started";
    public const string ChallengeEnded = "challenge_ended";
    public const string ChallengeNotStarted = "challenge_not_started";
    public const string SubmissionClosed = "submission_closed";

    // Recuperación de la contraseña y confirmación del correo (también usan InvalidCode).
    public const string EmailAlreadyConfirmed = "email_already_confirmed";

    // Salas de estudio (y códigos de correo erróneos, caducados o agotados).
    public const string InvalidCode = "invalid_code";
    public const string RoomLimit = "room_limit";
    public const string RoomFull = "room_full";
    public const string Removed = "removed";
    public const string InvalidState = "invalid_state";
    public const string NotEnoughParticipants = "not_enough_participants";

    public static string FromStatusCode(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => ValidationFailed,
        StatusCodes.Status401Unauthorized => Unauthorized,
        StatusCodes.Status403Forbidden => Forbidden,
        StatusCodes.Status404NotFound => NotFound,
        StatusCodes.Status405MethodNotAllowed => MethodNotAllowed,
        StatusCodes.Status413PayloadTooLarge => PayloadTooLarge,
        StatusCodes.Status415UnsupportedMediaType => UnsupportedMediaType,
        StatusCodes.Status429TooManyRequests => RateLimited,
        _ => InternalError
    };
}
