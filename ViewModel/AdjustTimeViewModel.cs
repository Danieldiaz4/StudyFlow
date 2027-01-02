using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Día que se puede elegir como final de la sesión; el texto es lo que enseña el selector.</summary>
public sealed record EndDayOption(DateTime Date, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// ViewModel de <c>AdjustTimePage</c>: termina la sesión en curso con el tiempo que de verdad se estudió o, con
/// <see cref="SessionParameter"/>, corrige una del historial. El tiempo solo se puede reducir.
/// </summary>
public sealed class AdjustTimeViewModel : BaseViewModel, IQueryAttributable
{
    public const string Route = AppRoutes.AdjustTime;
    /// <summary><see cref="StudySession"/> del historial que se corrige. Sin ella, la sesión en curso.</summary>
    public const string SessionParameter = "studySession";

    // La hora elegida no lleva segundos: pasarse menos de un minuto del tiempo medido no es un error.
    private static readonly TimeSpan MinuteTolerance = TimeSpan.FromMinutes(1);

    private readonly StudySessionService _session;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly TimeProvider _time;
    private readonly ILogger<AdjustTimeViewModel> _logger;
    private StudySession? _saved;
    private DateTime _startedAtUtc;
    private bool _loaded;
    private bool _closed;
    private bool _canUseEndTime;
    private bool _usesEndTime;
    private IReadOnlyList<EndDayOption> _days = Array.Empty<EndDayOption>();
    private EndDayOption? _endDay;
    private TimeSpan? _endTime;
    private string _endTimeText = string.Empty;
    private string _minutesText = string.Empty;
    private string? _inputError;

    public AdjustTimeViewModel(StudySessionService session, INavigationService navigation, IAccessibilityAnnouncer announcer,
        TimeProvider time, ILogger<AdjustTimeViewModel> logger)
    {
        _session = session;
        _navigation = navigation;
        _announcer = announcer;
        _time = time;
        _logger = logger;
        SelectEndTimeCommand = new RelayCommand(() => UsesEndTime = true);
        SelectMinutesCommand = new RelayCommand(() => UsesEndTime = false);
        SaveCommand = new AsyncRelayCommand(SaveAsync, OnSaveErrorAsync, () => CanEdit);
        CancelCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(".."), OnNavigationErrorAsync);
    }

    public bool IsSaved => _saved is not null;
    public string Title => IsSaved ? AppResources.AdjustTime_TitleSaved : AppResources.AdjustTime_Title;
    public bool CanEdit => _loaded && !_closed && !IsBusy;
    /// <summary>«Empezaste el jue 24 dic, 18:05» o «Sesión del jue 24 dic, 18:05».</summary>
    public string StartedLabel => !_loaded || _startedAtUtc == default ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, IsSaved ? AppResources.AdjustTime_StartedSaved : AppResources.AdjustTime_Started,
            FormatMoment(StartLocal));

    /// <summary>
    /// Con pausas o descansos, la hora de fin no dice cuánto se estudió: solo se piden los minutos. Tampoco se ofrece en el
    /// historial, porque una sesión guardada no conserva si los hubo.
    /// </summary>
    public bool CanUseEndTime { get => _canUseEndTime; private set => SetProperty(ref _canUseEndTime, value); }

    public bool UsesEndTime
    {
        get => _usesEndTime;
        private set
        {
            if (!SetProperty(ref _usesEndTime, value)) return;
            OnPropertyChanged(nameof(UsesMinutes));
            OnInputChanged();
        }
    }

    public bool UsesMinutes => !UsesEndTime;

    /// <summary>Del día en que empezó a hoy: «vie 1 ene», «Hoy, sáb 2 ene».</summary>
    public IReadOnlyList<EndDayOption> Days { get => _days; private set => SetProperty(ref _days, value); }

    public EndDayOption? EndDay
    {
        get => _endDay;
        // El Picker manda nulo al cambiar su lista: no es una elección.
        set { if (value is not null && SetProperty(ref _endDay, value)) OnEndChanged(); }
    }

    public TimeSpan? EndTime { get => _endTime; set { if (SetProperty(ref _endTime, value)) OnEndChanged(); } }

    /// <summary>La hora escrita (Windows): «19:35», «19.35» o «1935».</summary>
    public string EndTimeText
    {
        get => _endTimeText;
        set
        {
            if (!SetProperty(ref _endTimeText, value ?? string.Empty)) return;
            EndTime = ParseTime(_endTimeText);
        }
    }
    public string MinutesText { get => _minutesText; set { if (SetProperty(ref _minutesText, value ?? string.Empty)) OnInputChanged(); } }

    /// <summary>«1 h 30 min», o una raya mientras lo elegido no sea válido.</summary>
    public string ResultLabel => Read().Studied is { } studied ? FormatTime(studied) : "–";
    /// <summary>«en lugar de 214 h 32 min».</summary>
    public string OriginalLabel => _loaded
        ? string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_InsteadOf, FormatTime(Measured)) : string.Empty;

    public string? InputError
    {
        get => _inputError;
        private set { if (SetProperty(ref _inputError, value)) OnPropertyChanged(nameof(HasInputError)); }
    }

    public bool HasInputError => InputError is not null;

    public RelayCommand SelectEndTimeCommand { get; }
    public RelayCommand SelectMinutesCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand CancelCommand { get; }

    // Lo que marca el cronómetro: en la sesión en curso sigue subiendo mientras se elige.
    private TimeSpan Measured => _saved is { } saved ? TimeSpan.FromSeconds(saved.DurationSeconds) : _session.Studied;
    private DateTime StartLocal => TimeZoneInfo.ConvertTimeFromUtc(_startedAtUtc, _time.LocalTimeZone);

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (_loaded || !query.TryGetValue(SessionParameter, out var value) || value is not StudySession session) return;
        _saved = session;
        OnPropertyChanged(nameof(IsSaved));
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>Prepara el formulario una sola vez: volver a la página no pisa lo escrito.</summary>
    public void Initialize()
    {
        if (_loaded) return;
        _loaded = true;
        if (_saved is null && !_session.HasStarted)
        {
            Close(AppResources.AdjustTime_NotRunning);
            return;
        }
        _startedAtUtc = DateTime.SpecifyKind(_saved?.StartedAtUtc ?? _session.StartedAtUtc, DateTimeKind.Utc);
        var measured = Measured;
        // Si parece olvidada no se propone el tiempo medido: sin una duración elegida, hay que indicarlo.
        var proposed = _saved is null && _session.MayBeForgotten ? _session.FreeDuration ?? TimeSpan.Zero : measured;
        var end = TimeZoneInfo.ConvertTimeFromUtc(_startedAtUtc + proposed, _time.LocalTimeZone);

        var today = _time.GetLocalNow().Date;
        var first = StartLocal.Date;
        Days = Enumerable.Range(0, Math.Max(0, (today - first).Days) + 1).Select(i => DayOption(first.AddDays(i), today)).ToArray();
        _endDay = Days.FirstOrDefault(d => d.Date == end.Date) ?? Days[^1];
        // Siempre: el Picker pierde la elección al recibir la lista.
        OnPropertyChanged(nameof(EndDay));
        EndTime = new TimeSpan(end.Hour, end.Minute, 0);
        // Sin propuesta, el campo queda vacío con su ejemplo.
        _endTimeText = proposed > TimeSpan.Zero ? end.ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty;
        OnPropertyChanged(nameof(EndTimeText));
        MinutesText = proposed > TimeSpan.Zero ? ToMinutes(proposed).ToString(CultureInfo.CurrentCulture) : string.Empty;
        CanUseEndTime = !IsSaved && _session.CanAdjustByEndTime;
        UsesEndTime = CanUseEndTime;
        OnInputChanged();
        OnPropertyChanged(nameof(StartedLabel));
        NotifyCanEdit();
    }

    private async Task SaveAsync()
    {
        if (!CanEdit) return;
        ErrorMessage = null;
        // La sesión pudo terminarse, o empezar otra, desde otra pantalla.
        if (_saved is null && (!_session.HasStarted || _session.StartedAtUtc != _startedAtUtc))
        {
            Close(AppResources.AdjustTime_NotRunning);
            return;
        }
        var (studied, error) = Read();
        if (studied is not { } value)
        {
            InputError = error;
            _announcer.Announce(error!);
            return;
        }

        IsBusy = true;
        NotifyCanEdit();
        try
        {
            if (_saved is null) await _session.FinishAsync(value);
            // Sin cambios no hay nada que guardar; falso es que ya no existe o que se redujo desde otra pantalla.
            else if (value < Measured && !await _session.ReduceSavedAsync(_saved.Id, value))
            {
                Close(AppResources.AdjustTime_SessionGone);
                return;
            }
            // Guardado: si falla la vuelta, pulsar otra vez no lo repite.
            _closed = true;
        }
        finally
        {
            IsBusy = false;
            NotifyCanEdit();
        }
        _announcer.Announce(string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_SavedAnnouncement,
            StudyStatsService.FormatSpokenDuration(ToMinutes(value))));
        try { await _navigation.GoToAsync(".."); }
        catch (Exception ex) { await OnNavigationErrorAsync(ex); }
    }

    /// <summary>El tiempo elegido o por qué no vale.</summary>
    private (TimeSpan? Studied, string? Error) Read()
    {
        if (!_loaded || _startedAtUtc == default) return (null, null);
        var measured = Measured;
        if (UsesMinutes)
        {
            var max = Math.Max(1, ToMinutes(measured));
            return int.TryParse(MinutesText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var minutes) && minutes >= 1 && minutes <= max
                ? (Min(TimeSpan.FromMinutes(minutes), measured), null)
                : (null, string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_MinutesRange, max));
        }
        if (EndDay is not { Date: var date } || EndTime is not { } time) return (null, AppResources.AdjustTime_TimeFormat);
        // El inicio, también al minuto: de 18:05 a 19:35 son 90 minutos, aunque se empezara a las 18:05:40.
        var start = _startedAtUtc.AddTicks(-(_startedAtUtc.Ticks % TimeSpan.TicksPerMinute));
        var end = date + time;
        var zone = _time.LocalTimeZone;
        var studied = StudyStatsService.ToUtc(end, zone) - start;
        if (zone.IsAmbiguousTime(end))
        {
            // Hora repetida al atrasar el reloj: vale la segunda vuelta si la sesión llegó hasta ella.
            var offsets = zone.GetAmbiguousTimeOffsets(end);
            var second = studied + (offsets.Max() - offsets.Min());
            if (second < measured + MinuteTolerance) studied = second;
        }
        if (studied <= TimeSpan.Zero)
            return (null, string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_EndBeforeStartAt,
                StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture)));
        return studied >= measured + MinuteTolerance
            ? (null, string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_TooLong, FormatTime(measured)))
            : (Min(studied, measured), null);
    }

    private static EndDayOption DayOption(DateTime date, DateTime today)
    {
        var name = date.ToString(AppResources.AdjustTime_DayFormat, CultureInfo.CurrentCulture);
        return new(date, date == today ? string.Format(CultureInfo.CurrentCulture, AppResources.AdjustTime_Today, name) : name);
    }

    private static TimeSpan? ParseTime(string text) =>
        TimeOnly.TryParseExact(text.Trim().Replace('.', ':'), new[] { "H:mm", "HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToTimeSpan() : null;

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static int ToMinutes(TimeSpan time) => StudyStatsService.ToMinutes((int)time.TotalSeconds);
    private static string FormatTime(TimeSpan time) => StudyStatsService.FormatDuration(ToMinutes(time));

    /// <summary>«jue 24 dic, 18:05».</summary>
    internal static string FormatMoment(DateTime local) => local.ToString(AppResources.AdjustTime_MomentFormat, CultureInfo.CurrentCulture);

    // Con un día y una hora completos se dice al momento por qué no valen; a medio escribir, no.
    private void OnEndChanged()
    {
        OnInputChanged();
        if (UsesEndTime && EndTime is not null) InputError = Read().Error;
    }

    private void OnInputChanged()
    {
        InputError = null;
        OnPropertyChanged(nameof(ResultLabel));
        OnPropertyChanged(nameof(OriginalLabel));
    }

    private void NotifyCanEdit()
    {
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ya no hay nada que ajustar: se explica y solo queda volver.</summary>
    private void Close(string message)
    {
        _closed = true;
        ErrorMessage = message;
        _announcer.Announce(message);
        NotifyCanEdit();
    }

    private Task OnSaveErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo guardar el tiempo ajustado.");
        ErrorMessage = AppResources.AdjustTime_SaveFailed;
        _announcer.Announce(ErrorMessage);
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo volver desde el ajuste de tiempo.");
        ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }
}
