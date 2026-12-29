using StudyFlow.Services;

namespace StudyFlow
{
    public partial class App : Application
    {
        private readonly StudySessionService _session;
        private readonly StudyReminderService _reminders;
        private readonly ISharingSignals _sharing;
        private readonly StudyFlow.ViewModel.AppShellViewModel _shellViewModel;
        private readonly ThemeService _theme;
        private readonly AppForeground _foreground;
        private bool _remindersRescheduled;

        public App(StudySessionService session, StudyReminderService reminders, ISharingSignals sharing,
            StudyFlow.ViewModel.AppShellViewModel shellViewModel, StudyFlow.Helpers.IReducedMotionService reducedMotion,
            ThemeService theme, SessionSoundService sounds, AppForeground foreground)
        {
            // Antes de InitializeComponent: los behaviors creados por el XAML consultan Motion.IsReduced.
            StudyFlow.Helpers.Motion.Initialize(reducedMotion);
            _shellViewModel = shellViewModel;
            _session = session;
            _reminders = reminders;
            _sharing = sharing;
            _theme = theme;
            _foreground = foreground;
            // Solo se suscribe a la sesión: el audio se carga con el primer tono.
            sounds.Start();
            InitializeComponent();
            // Antes de crear la ventana, para no mostrar un instante el tema del sistema. Sin -=: los dos viven toda la ejecución.
            UserAppTheme = _theme.Theme;
            _theme.Changed += (_, _) => UserAppTheme = _theme.Theme;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            // El mínimo solo se aplica en escritorio: en móvil el tamaño lo pone el sistema.
            var window = new Window(new AppShell(_shellViewModel))
            {
                MinimumWidth = StudyFlow.Helpers.AdaptiveBreakpoints.MinWindowWidth,
                MinimumHeight = StudyFlow.Helpers.AdaptiveBreakpoints.MinWindowHeight,
            };
            // Reenvío del ciclo de vida: los avisos del Pomodoro se renuevan al salir y se revisan al volver.
            window.Activated += OnWindowActivated;
            window.Stopped += OnWindowStopped;
            window.Resumed += OnWindowResumed;
            window.Destroying += OnWindowDestroying;
            // Una vez por ejecución: si Android borró las alarmas (p. ej. al forzar la detención), se vuelven a
            // programar desde SQLite. No lanza, no pide permisos y no bloquea el arranque.
            if (!_remindersRescheduled)
            {
                _remindersRescheduled = true;
                _ = _reminders.RescheduleAsync();
                // Cola social pendiente (compartir y retirar): en segundo plano; sin cuenta, red o servidor no hace nada.
                _sharing.RequestFlush();
            }
            return window;
        }

        private void OnWindowActivated(object? sender, EventArgs e)
        {
            if (sender is not null) _foreground.Enter(sender);
        }

        // Los métodos del servicio no lanzan excepciones.
        private async void OnWindowStopped(object? sender, EventArgs e)
        {
            if (sender is not null) _foreground.Leave(sender);
            await _session.OnAppStoppedAsync();
        }

        // Al volver (p. ej. desde Ajustes) se revisa el permiso de alarmas exactas del Pomodoro y de los recordatorios,
        // y se reintenta la cola social (vuelve al momento).
        private async void OnWindowResumed(object? sender, EventArgs e)
        {
            if (sender is not null) _foreground.Enter(sender);
            _sharing.RequestFlush();
            await _session.RefreshAlertsIfStaleAsync();
            await _reminders.RefreshIfOnTimeChangedAsync();
        }

        private void OnWindowDestroying(object? sender, EventArgs e)
        {
            if (sender is not Window window) return;
            window.Activated -= OnWindowActivated;
            window.Stopped -= OnWindowStopped;
            window.Resumed -= OnWindowResumed;
            window.Destroying -= OnWindowDestroying;
        }
    }
}
