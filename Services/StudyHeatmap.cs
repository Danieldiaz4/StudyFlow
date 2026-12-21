namespace StudyFlow.Services;

/// <summary>53 semanas de calendario, de lunes a domingo. La última termina hoy.</summary>
public sealed class StudyHeatmap
{
    public const int Weeks = 53;
    private readonly int[] _seconds;
    public DateTime FirstMonday { get; }
    public DateTime Today { get; }
    public int ActiveDays { get; }
    public int BestStreak { get; }

    public StudyHeatmap(DateTime today, IReadOnlyDictionary<DateTime, (int Seconds, int Count)> days)
    {
        Today = today.Date;
        FirstMonday = Data.DBManager.WeekStartOf(Today).AddDays(-7 * (Weeks - 1));
        _seconds = new int[(Today - FirstMonday).Days + 1];
        var streak = 0;
        for (int i = 0; i < _seconds.Length; i++)
        {
            if (days.TryGetValue(FirstMonday.AddDays(i), out var day) && day.Seconds > 0)
            {
                _seconds[i] = day.Seconds;
                ActiveDays++;
                BestStreak = Math.Max(BestStreak, ++streak);
            }
            else streak = 0;
        }
    }

    public int SecondsOn(DateTime day) => _seconds[(day.Date - FirstMonday).Days];

    public static int Intensity(int seconds) => seconds switch
    {
        <= 0 => 0,
        < 15 * 60 => 1,
        < 30 * 60 => 2,
        < 60 * 60 => 3,
        _ => 4
    };

    /// <summary>
    /// Columnas con el nombre del mes: la primera visible y las que contienen el primer lunes de un mes, separadas al
    /// menos <paramref name="minColumns"/>. Si la primera cae a mitad de mes y el siguiente está demasiado cerca, le cede el sitio.
    /// </summary>
    public static IReadOnlyList<int> MonthLabelColumns(DateTime firstMonday, int columns, int minColumns)
    {
        var labels = new List<int> { 0 };
        for (int column = 1; column < columns; column++)
        {
            if (firstMonday.AddDays(column * 7).Day > 7) continue;
            if (column - labels[^1] >= minColumns) labels.Add(column);
            else if (labels is [0] && firstMonday.Day > 7) labels[0] = column;
        }
        return labels;
    }

    public bool HasSameActivity(StudyHeatmap other) =>
        Today == other.Today && _seconds.AsSpan().SequenceEqual(other._seconds);
}
