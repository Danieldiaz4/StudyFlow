using System.Globalization;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using SQLite;

namespace StudyFlow.Models;

public enum GoalStatus { PorEmpezar, EnProgreso, Completado, Archivado }
public enum GoalPriority { Baja, Media, Alta }

public sealed class StudyGoal : ObservableObject
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    [Indexed]
    public string TopicId { get; set; } = string.Empty;
    private string _title = string.Empty;
    private int _estimatedMinutes = 30;
    private GoalPriority _priority = GoalPriority.Media;
    private GoalStatus _status = GoalStatus.PorEmpezar;
    private int _studiedSeconds;
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public int EstimatedMinutes { get => _estimatedMinutes; set { if (SetProperty(ref _estimatedMinutes, value)) NotifyProgressChanged(); } }
    public GoalPriority Priority
    {
        get => _priority;
        set { if (SetProperty(ref _priority, value)) OnPropertyChanged(nameof(PriorityLabel)); }
    }
    /// <summary>Texto de la prioridad tal y como se muestra en la app.</summary>
    public string PriorityLabel => GetPriorityLabel(Priority);
    public GoalStatus Status
    {
        get => _status;
        set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(StatusLabel));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsNotArchived));
            OnPropertyChanged(nameof(IsArchived));
            OnPropertyChanged(nameof(IsCompleted));
        }
    }

    /// <summary>Tiempo de las sesiones terminadas; no se guarda en la tabla, se calcula con <c>DBManager</c>.</summary>
    [Ignore]
    public int StudiedSeconds { get => _studiedSeconds; set { if (SetProperty(ref _studiedSeconds, value)) NotifyProgressChanged(); } }
    public int StudiedMinutes => (int)Math.Round(StudiedSeconds / 60d, MidpointRounding.AwayFromZero);
    /// <summary>Minutos estudiados respecto a los estimados, de 0 a 1.</summary>
    public double Progress => EstimatedMinutes <= 0 ? 0 : Math.Min(1, StudiedMinutes / (double)EstimatedMinutes);
    public string ProgressLabel => string.Format(CultureInfo.CurrentCulture, AppResources.StudyGoal_ProgressLabel, StudiedMinutes, EstimatedMinutes);

    /// <summary>Por empezar o en progreso: se puede estudiar y completar.</summary>
    public bool IsActive => Status is GoalStatus.PorEmpezar or GoalStatus.EnProgreso;
    public bool IsNotArchived => Status != GoalStatus.Archivado;
    public bool IsArchived => Status == GoalStatus.Archivado;
    public bool IsCompleted => Status == GoalStatus.Completado;
    public string StatusLabel => GetStatusLabel(Status);

    private bool _isSelected;
    /// <summary>Objetivo elegido en la lista y detalle de Plan (escritorio). Solo de presentación: no se guarda.</summary>
    [Ignore]
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>Texto del estado tal y como se muestra en la app (también en la exportación CSV).</summary>
    public static string GetStatusLabel(GoalStatus status) => status switch
    {
        GoalStatus.PorEmpezar => AppResources.StudyGoal_StatusNotStarted,
        GoalStatus.EnProgreso => AppResources.StudyGoal_StatusInProgress,
        GoalStatus.Completado => AppResources.StudyGoal_StatusCompleted,
        GoalStatus.Archivado => AppResources.StudyGoal_StatusArchived,
        _ => status.ToString()
    };

    /// <summary>Texto de la prioridad tal y como se muestra en la app.</summary>
    public static string GetPriorityLabel(GoalPriority priority) => priority switch
    {
        GoalPriority.Baja => AppResources.StudyGoal_PriorityLow,
        GoalPriority.Media => AppResources.StudyGoal_PriorityMedium,
        GoalPriority.Alta => AppResources.StudyGoal_PriorityHigh,
        _ => priority.ToString()
    };

    private void NotifyProgressChanged()
    {
        OnPropertyChanged(nameof(StudiedMinutes));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressLabel));
    }
}
