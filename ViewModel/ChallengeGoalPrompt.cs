using System.Globalization;
using StudyFlow.Dialogs;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.ViewModel;

/// <summary>
/// Diálogo de la meta de un reto, común a «Aceptar» en la lista de «Retos» y en el detalle y a «Cambiar mi meta»: la pide
/// hasta que sea válida (el texto escrito no se pierde) o se cancele.
/// </summary>
public static class ChallengeGoalPrompt
{
    public static async Task<int?> AskAsync(IDialogService dialogs, string title, string intro, string initialValue, string accept)
    {
        var message = intro;
        var draft = initialValue;
        while (true)
        {
            var input = await dialogs.PromptAsync(title, message, draft, accept, AppResources.Common_Cancel, Keyboard.Numeric, 4);
            if (input is null) return null;
            var error = int.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var minutes)
                ? ChallengeRules.ValidateGoalMinutes(minutes)
                : AppResources.ChallengeDetail_GoalNotNumber;
            if (error is null) return minutes;
            draft = input;
            message = $"{error}\n\n{intro}";
        }
    }

    /// <summary>Pide la meta para aceptar la invitación a <paramref name="title"/>, explicando qué se comparte.</summary>
    public static Task<int?> AskToAcceptAsync(IDialogService dialogs, string title) =>
        AskAsync(dialogs, string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_JoinTitle, title),
            $"{ChallengeMessages.GoalHelp}\n\n{ChallengeMessages.SharedWithGroupText}", string.Empty,
            AppResources.ChallengeDetail_AcceptAction);
}
