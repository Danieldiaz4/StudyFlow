using System.Globalization;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Calendario del mes de Hoy en Windows (parte de <see cref="WeekPlanModel"/>, que pone las reglas y los cambios): los días
/// del mes con sus bloques y lo estudiado, el día elegido y el paso de un mes a otro.
/// </summary>
public sealed class MonthPlanModel : ObservableObject
{
    private readonly WeekPlanService _service;
    private readonly Func<DateTime, DateTime, ILookup<DateTime, BlockProgress>, IReadOnlyDictionary<DateTime, int>, WeekPlanDay> _createDay;
    private readonly Func<Exception, Task> _onError;
    private DateTime _today;
    private DateTime _month;
    private DateTime _selectedDate;
    private MonthPlan? _plan;
    private WeekPlanDay? _selectedDay;
    private int _version;

    /// <param name="createDay">Crea un día con su fecha, la de hoy, los bloques y lo estudiado.</param>
    public MonthPlanModel(WeekPlanService service,
        Func<DateTime, DateTime, ILookup<DateTime, BlockProgress>, IReadOnlyDictionary<DateTime, int>, WeekPlanDay> createDay,
        Func<Exception, Task> onError)
    {
        _service = service;
        _createDay = createDay;
        _onError = onError;
        // Sin AsyncRelayCommand: se desactivaría mientras lee y el botón perdería el foco del teclado. Pulsar varias veces
        // seguidas es seguro: solo se muestra la última lectura.
        PreviousCommand = new RelayCommand(() => _ = GoToAsync(_month.AddMonths(-1)));
        NextCommand = new RelayCommand(() => _ = GoToAsync(_month.AddMonths(1)), () => CanGoNext);
        TodayCommand = new RelayCommand(GoToToday);
        SelectCommand = new RelayCommand<DateTime>(Select);
    }

    /// <summary>Semanas completas, de lunes a domingo: los primeros y los últimos días pueden ser de otro mes.</summary>
    public IReadOnlyList<WeekPlanDay> Days { get; private set; } = [];
    /// <summary>Día 1 del mes que se ve.</summary>
    public DateTime Month => _plan?.Month ?? default;
    /// <summary>«Diciembre de 2026».</summary>
    public string Title => _plan is null ? string.Empty
        : StudyBlockPrompt.Capitalize(Month.ToString(AppResources.Calendar_MonthFormat, CultureInfo.CurrentCulture));
    public bool CanGoNext => _month < WeekPlanService.MonthOf(_service.LastDay);
    /// <summary>No se ve el mes de hoy o hay otro día elegido.</summary>
    public bool ShowGoToToday => _plan is not null && (_selectedDate != _today || Month != WeekPlanService.MonthOf(_today));
    public DateTime SelectedDate => _selectedDate;
    public WeekPlanDay? SelectedDay { get => _selectedDay; private set => SetProperty(ref _selectedDay, value); }

    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand TodayCommand { get; }
    public RelayCommand<DateTime> SelectCommand { get; }

    /// <summary>Lee el mes que se ve. Al cambiar de día con la app abierta, lo que seguía a hoy lo sigue siguiendo.</summary>
    internal async Task LoadAsync()
    {
        var today = _service.Today;
        if (_today != today)
        {
            if (_month == WeekPlanService.MonthOf(_today)) _month = WeekPlanService.MonthOf(today);
            if (_selectedDate == _today) _selectedDate = today;
            _today = today;
        }
        var version = ++_version;
        try
        {
            var plan = await _service.LoadMonthAsync(_month);
            // Mientras tanto se ha pedido otro mes o datos más recientes.
            if (version == _version) Show(plan);
        }
        catch when (version == _version && _plan is { } shown && shown.Month != _month)
        {
            // Se queda en el mes que se veía.
            _month = shown.Month;
            _selectedDate = SelectedDay?.Date ?? _today;
            throw;
        }
    }

    /// <summary>Como <see cref="LoadAsync"/>, pero avisa del error en vez de lanzarlo.</summary>
    internal async Task RefreshAsync()
    {
        try { await LoadAsync(); }
        catch (Exception ex) { await _onError(ex); }
    }

    /// <summary>Muestra otro mes, con hoy elegido si es el suyo y, si no, el día 1. No lanza.</summary>
    internal Task GoToAsync(DateTime month)
    {
        if (month > WeekPlanService.MonthOf(_service.LastDay)) return Task.CompletedTask;
        _month = month;
        _selectedDate = month == WeekPlanService.MonthOf(_today) ? _today : month;
        return RefreshAsync();
    }

    private void GoToToday()
    {
        if (Month == WeekPlanService.MonthOf(_today) && Month == _month) Select(_today);
        else _ = GoToAsync(WeekPlanService.MonthOf(_today));
    }

    private void Select(DateTime date)
    {
        if (Days.FirstOrDefault(d => d.Date == date) is not { } day) return;
        _selectedDate = date;
        SelectedDay = day;
        OnPropertyChanged(nameof(SelectedDate));
        OnPropertyChanged(nameof(ShowGoToToday));
    }

    private void Show(MonthPlan plan)
    {
        _plan = plan;
        var blocks = plan.Blocks.ToLookup(b => b.Block.Date);
        Days = Enumerable.Range(0, (plan.LastDay - plan.FirstDay).Days + 1)
            .Select(i => _createDay(plan.FirstDay.AddDays(i), plan.Today, blocks, plan.StudiedByDay))
            .ToList();
        var selected = Days.FirstOrDefault(d => d.Date == _selectedDate) ?? Days.First(d => d.Date == plan.Month);
        _selectedDate = selected.Date;
        // Igual que se veía: el panel no se recrea y no se pierde el foco.
        if (SelectedDay is null || !SelectedDay.LooksLike(selected)) SelectedDay = selected;
        // Primero el mes y el día elegido: la vista se redibuja al recibir los días.
        OnPropertyChanged(nameof(Month));
        OnPropertyChanged(nameof(SelectedDate));
        OnPropertyChanged(nameof(Days));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(ShowGoToToday));
        NextCommand.NotifyCanExecuteChanged();
    }
}
