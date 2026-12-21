using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

public sealed class WelcomeViewModel : BaseViewModel
{
    public const string Route = "WelcomePage";
    private readonly WelcomeService _welcome;
    private readonly INavigationService _navigation;
    private readonly IKeyboardShortcutService _shortcuts;
    private readonly ILogger<WelcomeViewModel> _logger;
    private StudyGoal? _goal;
    private string _weeklyMinutes = "150";
    private int _step;

    public WelcomeViewModel(StudyPlanViewModel form, WelcomeService welcome, INavigationService navigation,
        IKeyboardShortcutService shortcuts, ILogger<WelcomeViewModel> logger)
    {
        Form = form;
        _welcome = welcome;
        _navigation = navigation;
        _shortcuts = shortcuts;
        _logger = logger;
        NextCommand = Command(AdvanceAsync);
        SkipCommand = Command(() => IsLast ? ExitAsync() : NextStep());
        ExitCommand = Command(ExitAsync);
        ReminderCommand = Command(() => navigation.GoToAsync(RemindersViewModel.Route));
    }

    // Instancia independiente del formulario. No se inicializa la página Plan ni se escuchan sus atajos.
    public StudyPlanViewModel Form { get; }
    public string WeeklyMinutes { get => _weeklyMinutes; set => SetProperty(ref _weeklyMinutes, value); }
    public int StepIndex => _step;
    public string StepLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Welcome_Step, _step + 1);
    public bool IsFirst => _step == 0;
    public bool IsWeekly => _step == 1;
    public bool IsLast => _step == 2;
    public bool HasGoal => _goal is not null;
    public bool ShowGoal => IsLast && HasGoal;
    public bool CanSkip => !IsLast || HasGoal;
    public bool CanInteract => !IsBusy;
    public string SkipText => IsLast ? AppResources.Welcome_Later : AppResources.Welcome_Skip;
    public string Heading => IsFirst ? AppResources.Welcome_Goal : IsWeekly ? AppResources.Welcome_Weekly :
        HasGoal ? AppResources.Welcome_Ready : AppResources.Welcome_NoGoal;
    public string Intro => IsFirst ? AppResources.Welcome_GoalIntro : IsWeekly ? AppResources.Welcome_WeeklyIntro :
        HasGoal ? AppResources.Welcome_ReadyIntro : AppResources.Welcome_NoGoalIntro;
    public string NextText => IsFirst ? AppResources.StudyPlan_SaveGoal : IsWeekly ? AppResources.Welcome_Save :
        HasGoal ? AppResources.Welcome_Start : AppResources.Welcome_Exit;
    public string GoalTitle => _goal?.Title ?? string.Empty;
    public string GoalDetail => _goal is null ? string.Empty : StudyStatsService.FormatDuration(_goal.EstimatedMinutes);

    public AsyncRelayCommand NextCommand { get; }
    public AsyncRelayCommand SkipCommand { get; }
    public AsyncRelayCommand ExitCommand { get; }
    public AsyncRelayCommand ReminderCommand { get; }

    public Task InitializeAsync()
    {
        _shortcuts.ShortcutInvoked -= OnShortcut;
        _shortcuts.ShortcutInvoked += OnShortcut;
        return Task.CompletedTask;
    }

    public void Suspend() => _shortcuts.ShortcutInvoked -= OnShortcut;

    private void OnShortcut(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut != KeyboardShortcut.GoBack) return;
        e.Handled = true;
        ExitCommand.Execute(null);
    }

    private AsyncRelayCommand Command(Func<Task> action) => new(async () =>
    {
        IsBusy = true;
        OnPropertyChanged(nameof(CanInteract));
        ErrorMessage = null;
        try { await action(); }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanInteract));
        }
    }, ex =>
    {
        _logger.LogError(ex, "No se pudo completar el paso {Step} de bienvenida.", _step + 1);
        ErrorMessage = AppResources.Welcome_Error;
        return Task.CompletedTask;
    }, () => !IsBusy);

    private async Task AdvanceAsync()
    {
        if (IsLast)
        {
            if (_goal is null) await ExitAsync();
            else
            {
                _welcome.Complete();
                await _navigation.GoToAsync($"../{StudyPlanViewModel.SessionRoute}",
                    new Dictionary<string, object> { [SessionViewModel.GoalParameter] = _goal });
            }
            return;
        }
        if (IsFirst)
        {
            _goal = await Form.SaveFormAsync();
            if (_goal is null) return;
            OnPropertyChanged(nameof(HasGoal));
            OnPropertyChanged(nameof(GoalTitle));
            OnPropertyChanged(nameof(GoalDetail));
        }
        else if (!await _welcome.SetWeeklyGoalAsync(WeeklyMinutes))
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, AppResources.StudyPlan_InvalidWeeklyGoal,
                StudyStatsService.MaxWeeklyGoalMinutesLabel);
            return;
        }
        await NextStep();
    }

    private Task NextStep()
    {
        _step++;
        OnPropertyChanged(nameof(StepIndex));
        OnPropertyChanged(nameof(StepLabel));
        OnPropertyChanged(nameof(IsFirst));
        OnPropertyChanged(nameof(IsWeekly));
        OnPropertyChanged(nameof(IsLast));
        OnPropertyChanged(nameof(ShowGoal));
        OnPropertyChanged(nameof(CanSkip));
        OnPropertyChanged(nameof(SkipText));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Intro));
        OnPropertyChanged(nameof(NextText));
        return Task.CompletedTask;
    }

    private Task ExitAsync()
    {
        _welcome.Complete();
        return _navigation.GoToAsync("..");
    }
}
