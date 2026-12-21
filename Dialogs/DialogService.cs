using StudyFlow.Resources.Strings;

namespace StudyFlow.Dialogs;

/// <summary>Único punto de la app que llama a los diálogos nativos de la página activa.</summary>
public sealed class DialogService : IDialogService
{
    private static Page? CurrentPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    public Task ShowAlertAsync(string title, string message, string? cancel = null) =>
        CurrentPage?.DisplayAlertAsync(title, message, cancel ?? AppResources.Dialog_Understood) ?? Task.CompletedTask;

    public Task<bool> ConfirmAsync(string title, string message, string accept, string? cancel = null) =>
        CurrentPage?.DisplayAlertAsync(title, message, accept, cancel ?? AppResources.Common_Cancel) ?? Task.FromResult(false);

    public Task<string?> PromptAsync(string title, string message, string initialValue, string? accept = null,
        string? cancel = null, Keyboard? keyboard = null, int maxLength = -1) =>
        CurrentPage?.DisplayPromptAsync(title, message, accept ?? AppResources.Common_Save, cancel ?? AppResources.Common_Cancel,
            initialValue: initialValue, maxLength: maxLength,
            keyboard: keyboard ?? Keyboard.Default)
        ?? Task.FromResult<string?>(null);

    public async Task<string?> ChooseAsync(string title, string cancel, string? destruction, params string[] options)
    {
        if (CurrentPage is not { } page) return null;
        var choice = await page.DisplayActionSheetAsync(title, cancel, destruction, options);
        // Cancelar devuelve su texto en algunas plataformas y null en otras (o al tocar fuera): siempre null.
        if (choice is null || choice == cancel) return null;
        return choice == destruction || options.Contains(choice) ? choice : null;
    }
}
