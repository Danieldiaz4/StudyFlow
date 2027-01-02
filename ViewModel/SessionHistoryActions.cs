using System.Globalization;
using System.Windows.Input;
using StudyFlow.Dialogs;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Pantalla con historial: la fila (<c>SessionHistoryRowTemplate</c>) busca aquí el comando de sus «•••».</summary>
public interface ISessionHistoryHost
{
    ICommand SessionActionsCommand { get; }
}

public enum SessionHistoryAction { None, Correcting, Deleted }

/// <summary>Acciones de una sesión guardada, comunes a Sesión y Plan: corregir la duración o borrarla.</summary>
public static class SessionHistoryActions
{
    public static async Task<SessionHistoryAction> RunAsync(IDialogService dialogs, INavigationService navigation,
        StudySessionService service, StudySession session)
    {
        var correct = AppResources.SessionHistory_Correct;
        var delete = AppResources.SessionHistory_Delete;
        var name = string.Format(CultureInfo.CurrentCulture, AppResources.SessionHistory_Name, session.DateLabel, session.DurationLabel);
        var choice = await dialogs.ChooseAsync(name, AppResources.Common_Cancel, delete, correct);
        if (choice == correct)
        {
            await navigation.GoToAsync(AdjustTimeViewModel.Route, new ShellNavigationQueryParameters { [AdjustTimeViewModel.SessionParameter] = session });
            return SessionHistoryAction.Correcting;
        }
        if (choice != delete) return SessionHistoryAction.None;
        var message = session.HasCompletedTasks ? AppResources.SessionHistory_DeleteMessageTasks : AppResources.SessionHistory_DeleteMessage;
        if (!await dialogs.ConfirmAsync(AppResources.SessionHistory_DeleteTitle, string.Format(CultureInfo.CurrentCulture, message, name), delete))
            return SessionHistoryAction.None;
        await service.DeleteSavedAsync(session.Id);
        return SessionHistoryAction.Deleted;
    }
}
