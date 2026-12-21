using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Models;

/// <summary>Grupo de presentación: un tema con sus objetivos para la <c>CollectionView</c> agrupada.</summary>
public sealed class TopicGroup(StudyTopic topic, IEnumerable<StudyGoal> goals) : ObservableCollection<StudyGoal>(goals)
{
    private int? _weeklyGoalMinutes;

    public StudyTopic Topic { get; } = topic;
    public string Name => Topic.Name;
    /// <summary>«1 objetivo» / «3 objetivos».</summary>
    public string GoalCountLabel => FormatGoalCount(Count);

    /// <summary>«1 objetivo» / «3 objetivos» (también en el resumen de Plan).</summary>
    public static string FormatGoalCount(int count) => count == 1
        ? AppResources.TopicGroup_GoalCountOne
        : string.Format(CultureInfo.CurrentCulture, AppResources.TopicGroup_GoalCountOther, count);

    /// <summary>Meta semanal del tema en minutos, o <see langword="null"/> si no tiene.</summary>
    public int? WeeklyGoalMinutes
    {
        get => _weeklyGoalMinutes;
        set
        {
            if (_weeklyGoalMinutes == value) return;
            _weeklyGoalMinutes = value;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WeeklyGoalMinutes)));
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WeeklyGoalLabel)));
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WeeklyGoalDescription)));
        }
    }
    /// <summary>«120 min/sem» o «Fijar meta».</summary>
    public string WeeklyGoalLabel => WeeklyGoalMinutes is { } minutes
        ? string.Format(CultureInfo.CurrentCulture, AppResources.TopicGroup_WeeklyGoalLabel, minutes)
        : AppResources.TopicGroup_SetGoal;
    /// <summary>«Meta semanal de C#: 1 minuto» o «Sin meta semanal para C#»; la acción va en el Hint del botón.</summary>
    public string WeeklyGoalDescription => WeeklyGoalMinutes is { } minutes
        ? string.Format(CultureInfo.CurrentCulture, AppResources.TopicGroup_WeeklyGoalDescription, Name, StudyStatsService.FormatSpokenDuration(minutes))
        : string.Format(CultureInfo.CurrentCulture, AppResources.TopicGroup_NoWeeklyGoalDescription, Name);

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(GoalCountLabel)));
    }
}
