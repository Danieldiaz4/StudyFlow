namespace StudyFlow.Dialogs;

/// <summary>Muestra alertas, confirmaciones, hojas de acciones y peticiones de texto sin que el ViewModel dependa de <c>Page</c>.</summary>
public interface IDialogService
{
    Task ShowAlertAsync(string title, string message, string? cancel = null);
    Task<bool> ConfirmAsync(string title, string message, string accept, string? cancel = null);

    /// <param name="cancel">Texto del botón de cerrar o cancelar; null usa el texto por defecto («Entendido» en las alertas, «Cancelar» en el resto).</param>
    /// <param name="maxLength">Máximo de caracteres del campo; -1 sin límite.</param>
    Task<string?> PromptAsync(string title, string message, string initialValue, string? accept = null,
        string? cancel = null, Keyboard? keyboard = null, int maxLength = -1);

    /// <summary>
    /// Hoja de acciones nativa: devuelve la opción elegida (el texto de <paramref name="destruction"/> o de una de
    /// <paramref name="options"/>), o null si se cancela o se cierra sin elegir.
    /// </summary>
    /// <param name="destruction">Opción destructiva opcional (en iOS se pinta en rojo); null si no hay.</param>
    Task<string?> ChooseAsync(string title, string cancel, string? destruction, params string[] options);
}
