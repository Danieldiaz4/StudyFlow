using System.Globalization;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// «¿Se te olvidó parar?»: ajustar el tiempo, seguir estudiando o descartar. Lo comparten Hoy y Sesión, que llaman a
/// <see cref="Refresh"/> con su reloj.
/// </summary>
public sealed class ForgottenSessionModel : ObservableObject
{
    private readonly StudySessionService _session;
    private readonly TimeProvider _time;
    private bool _isVisible;
    private string _runningSince = string.Empty;

    /// <param name="beforeLeaving">Trabajo pendiente de la pantalla antes de abrir el ajuste (guardar las tareas marcadas).</param>
    /// <param name="afterDiscard">Lo que la pantalla prepara para la próxima sesión tras descartar esta.</param>
    public ForgottenSessionModel(StudySessionService session, IDialogService? dialogs, INavigationService navigation, TimeProvider time,
        Func<Exception, Task> onError, Func<Task>? beforeLeaving = null, Action? afterDiscard = null)
    {
        _session = session;
        _time = time;
        AdjustCommand = new AsyncRelayCommand(async () =>
        {
            if (beforeLeaving is not null) await beforeLeaving();
            await navigation.GoToAsync(AdjustTimeViewModel.Route);
        }, onError);
        KeepStudyingCommand = new RelayCommand(_session.ConfirmStillStudying);
        DiscardCommand = new AsyncRelayCommand(async () =>
        {
            if (dialogs is null || !await dialogs.ConfirmAsync(AppResources.Forgotten_DiscardTitle, AppResources.Forgotten_DiscardMessage,
                    AppResources.Forgotten_DiscardAccept)) return;
            await _session.DiscardAsync();
            afterDiscard?.Invoke();
        }, onError);
    }

    public bool IsVisible
    {
        get => _isVisible;
        private set { if (SetProperty(ref _isVisible, value)) OnPropertyChanged(nameof(IsHidden)); }
    }

    public bool IsHidden => !IsVisible;
    /// <summary>«En marcha desde el jue 24 dic, 18:05».</summary>
    public string RunningSince { get => _runningSince; private set => SetProperty(ref _runningSince, value); }

    public AsyncRelayCommand AdjustCommand { get; }
    public RelayCommand KeepStudyingCommand { get; }
    public AsyncRelayCommand DiscardCommand { get; }

    /// <summary>Se llama con cada tic: solo notifica si algo cambia.</summary>
    public void Refresh()
    {
        var forgotten = _session.MayBeForgotten;
        if (forgotten && !IsVisible && _session.RunningSince is { } since)
            RunningSince = string.Format(CultureInfo.CurrentCulture, AppResources.Forgotten_RunningSince,
                AdjustTimeViewModel.FormatMoment(TimeZoneInfo.ConvertTime(since, _time.LocalTimeZone).DateTime));
        IsVisible = forgotten;
    }
}
