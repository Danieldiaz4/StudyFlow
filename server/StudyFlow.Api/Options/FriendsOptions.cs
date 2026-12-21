namespace StudyFlow.Api.Options;

/// <summary>Límites de invitaciones y amistades (sección <c>Friends</c>).</summary>
public sealed class FriendsOptions
{
    public const string SectionName = "Friends";

    /// <summary>Amistades por cuenta.</summary>
    public int MaxFriends { get; set; } = 100;

    /// <summary>Solicitudes enviadas pendientes por cuenta.</summary>
    public int MaxPendingOutgoingRequests { get; set; } = 20;

    /// <summary>Vigencia de un código de invitación desde que se crea.</summary>
    public int InvitationLifetimeDays { get; set; } = 7;

    /// <summary>Bloqueos por cuenta (orientativo, como los demás límites).</summary>
    public int MaxBlocks { get; set; } = 500;
}
