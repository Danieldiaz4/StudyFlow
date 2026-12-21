namespace StudyFlow.Models;

/// <summary>
/// Datos públicos de la cuenta con la que se ha entrado en este dispositivo (sin tokens). <see cref="EmailConfirmed"/>:
/// el correo se ha confirmado con un código (es opcional: sin confirmarlo se puede usar todo).
/// </summary>
public sealed record AccountInfo(Guid AccountId, string Email, string DisplayName, bool EmailConfirmed = false);
