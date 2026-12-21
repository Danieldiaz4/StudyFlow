using StudyFlow.Data;

namespace StudyFlow.Services;

/// <summary>La bienvenida solo se ofrece antes de crear el primer tema u objetivo.
/// La decisión de omitirla o terminarla pertenece al dispositivo, fuera de las copias de StudyFlow.</summary>
public sealed class WelcomeService(DBManager db, IPreferences preferences, StudyStatsService stats)
{
    private readonly string _completionKey = CompletionKey();

    public async Task<bool> ShouldShowAsync()
    {
        if (preferences.Get(_completionKey, false, PreferencesDeviceIdStore.SharedName)) return false;
        return !await db.HasTopicsOrGoalsAsync().ConfigureAwait(false);
    }

    public void Complete() => preferences.Set(_completionKey, true, PreferencesDeviceIdStore.SharedName);

    /// <summary>Omitir este paso no elimina una meta. Solo una entrada válida modifica la meta global.</summary>
    public async Task<bool> SetWeeklyGoalAsync(string minutes)
    {
        if (!int.TryParse(minutes, out var value) || !StudyStatsService.IsValidWeeklyGoal(value)) return false;
        await stats.SaveWeeklyGoalAsync(null, value).ConfigureAwait(false);
        return true;
    }

    private static string CompletionKey()
    {
        const string key = "welcome.completed";
#if DEBUG
        // Cada ejecución visual aislada tiene su propia marca, incluso si se vuelve a abrir la app.
        var directory = Environment.GetEnvironmentVariable("STUDYFLOW_TEST_DATA_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(directory));
            return key + "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }
#endif
        return key;
    }
}
