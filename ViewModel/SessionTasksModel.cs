using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.ViewModel;

/// <summary>Fila de una tarea abierta. Marcar la casilla la guarda al momento.</summary>
public sealed class SessionTaskItem : ObservableObject
{
    private readonly Action<SessionTaskItem> _doneChanged;
    private bool _isDone;

    public SessionTaskItem(SessionTask task, Action<SessionTaskItem> doneChanged, Func<SessionTaskItem, Task> remove, Func<Exception, Task> onError)
    {
        _doneChanged = doneChanged;
        _isDone = task.IsDone;
        Id = task.Id;
        Title = task.Title;
        ToggleCommand = new RelayCommand(() => IsDone = !IsDone);
        RemoveCommand = new AsyncRelayCommand(() => remove(this), onError);
    }

    public string Id { get; }
    public string Title { get; }
    public bool IsDone { get => _isDone; set { if (SetProperty(ref _isDone, value)) _doneChanged(this); } }
    public string RemoveDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Session_TaskRemoveDescription, Title);
    public RelayCommand ToggleCommand { get; }
    public AsyncRelayCommand RemoveCommand { get; }
}

/// <summary>
/// Tareas de la sesión (parte de <see cref="SessionViewModel"/>): lo que la persona quiere ver en su rato de estudio. Las
/// hechas se ligan a la sesión al finalizarla; las demás siguen ahí la próxima vez que abra el objetivo.
/// </summary>
public sealed class SessionTasksModel : ObservableObject
{
    private readonly DBManager _db;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private string? _goalId;
    private int _loadVersion;
    // Cambios hechos en la lista: una lectura que coincide con uno se repite.
    private int _edits;
    private string _newTitle = string.Empty;
    private string? _message;
    // Las casillas se guardan en orden y de una en una: gana siempre la última pulsación.
    private Task _saving = Task.CompletedTask;

    public SessionTasksModel(DBManager db, TimeProvider time, ILogger logger)
    {
        _db = db;
        _time = time;
        _logger = logger;
        AddCommand = new AsyncRelayCommand(AddAsync, OnErrorAsync);
    }

    /// <summary>Como mucho <see cref="SessionTask.MaxOpenPerGoal"/> filas.</summary>
    public ObservableCollection<SessionTaskItem> Items { get; } = [];
    public bool HasItems => Items.Count > 0;
    public string NewTitle { get => _newTitle; set => SetProperty(ref _newTitle, value); }
    /// <summary>«1 de 3 completadas» o «¡Todas completadas!».</summary>
    public string ProgressLabel
    {
        get
        {
            var done = Items.Count(i => i.IsDone);
            return HasItems && done == Items.Count
                ? AppResources.Session_TasksAllDone
                : string.Format(CultureInfo.CurrentCulture, AppResources.Session_TasksProgress, done, Items.Count);
        }
    }
    /// <summary>Límite alcanzado o fallo al guardar.</summary>
    public string? Message { get => _message; private set { if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public AsyncRelayCommand AddCommand { get; }

    /// <summary>Carga las tareas abiertas del objetivo (ninguna sin objetivo). No lanza.</summary>
    public async Task LoadAsync(string? goalId)
    {
        var version = ++_loadVersion;
        if (_goalId != goalId)
        {
            _goalId = goalId;
            NewTitle = string.Empty;
            Message = null;
            Items.Clear();
            NotifyItems();
        }
        if (goalId is null) return;
        try
        {
            List<SessionTask> tasks;
            int edits;
            do
            {
                edits = _edits;
                await FlushAsync();
                tasks = await _db.GetOpenSessionTasksAsync(goalId);
                // Hay otra carga más reciente: esta ya no vale.
                if (version != _loadVersion) return;
            }
            while (edits != _edits);
            Items.Clear();
            foreach (var task in tasks) Items.Add(CreateItem(task));
            NotifyItems();
        }
        catch (Exception ex)
        {
            await OnErrorAsync(ex);
        }
    }

    /// <summary>Espera a que se guarden las casillas marcadas (antes de finalizar la sesión). No lanza.</summary>
    public Task FlushAsync() => _saving;

    private async Task AddAsync()
    {
        var title = NewTitle.Trim();
        if (title.Length == 0 || _goalId is not { } goalId) return;
        if (Items.Count >= SessionTask.MaxOpenPerGoal)
        {
            Message = string.Format(CultureInfo.CurrentCulture, AppResources.Session_TasksLimit, SessionTask.MaxOpenPerGoal);
            return;
        }
        if (title.Length > SessionTask.MaxTitleLength) title = title[..SessionTask.MaxTitleLength];
        var task = new SessionTask { GoalId = goalId, Title = title, CreatedAtUtc = _time.GetUtcNow().UtcDateTime };
        await _db.AddSessionTaskAsync(task);
        // Mientras se guardaba pudo elegirse otro objetivo o recargarse la lista con la tarea ya dentro.
        if (_goalId != goalId) return;
        _edits++;
        if (Items.All(i => i.Id != task.Id)) Items.Add(CreateItem(task));
        NewTitle = string.Empty;
        Message = null;
        NotifyItems();
    }

    private async Task RemoveAsync(SessionTaskItem item)
    {
        await _db.DeleteSessionTaskAsync(item.Id);
        _edits++;
        Items.Remove(item);
        Message = null;
        NotifyItems();
    }

    private void OnDoneChanged(SessionTaskItem item)
    {
        _edits++;
        OnPropertyChanged(nameof(ProgressLabel));
        _saving = SaveDoneAsync(_saving, item.Id, item.IsDone);
    }

    private async Task SaveDoneAsync(Task previous, string id, bool isDone)
    {
        await previous;
        try
        {
            await _db.SetSessionTaskDoneAsync(id, isDone);
        }
        catch (Exception ex)
        {
            await OnErrorAsync(ex);
        }
    }

    private SessionTaskItem CreateItem(SessionTask task) => new(task, OnDoneChanged, RemoveAsync, OnErrorAsync);

    private void NotifyItems()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ProgressLabel));
    }

    private Task OnErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudieron cargar o guardar las tareas de la sesión.");
        Message = AppResources.Session_TasksError;
        return Task.CompletedTask;
    }
}
