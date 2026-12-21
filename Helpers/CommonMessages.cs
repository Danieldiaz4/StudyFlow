using StudyFlow.Resources.Strings;

namespace StudyFlow.Helpers;

/// <summary>
/// Textos genéricos que comparten varias pantallas sociales (Amigos, Retos, Salas…), para que ningún ViewModel dependa
/// de otro solo por sus mensajes. Salen de <see cref="AppResources"/> en el idioma de la interfaz.
/// </summary>
public static class CommonMessages
{
    public static string UnexpectedErrorMessage => AppResources.Common_UnexpectedError;
    public static string CheckDataMessage => AppResources.Common_CheckData;
    public static string StorageFailedMessage => AppResources.Common_StorageFailed;
    public static string ServerUnavailableMessage => AppResources.Common_ServerUnavailable;
}
