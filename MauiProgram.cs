using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Services;
using StudyFlow.ViewModel;
using StudyFlow.Views;

namespace StudyFlow
{
    public static class MauiProgram
    {
        private static string DatabaseDirectory()
        {
#if DEBUG
            // Ejecuciones visuales aisladas: nunca está disponible en Release.
            var testDirectory = Environment.GetEnvironmentVariable("STUDYFLOW_TEST_DATA_DIRECTORY");
            if (!string.IsNullOrWhiteSpace(testDirectory))
            {
                if (!Path.IsPathFullyQualified(testDirectory))
                    throw new InvalidOperationException("STUDYFLOW_TEST_DATA_DIRECTORY debe ser una ruta absoluta.");
                Directory.CreateDirectory(testDirectory);
                return testDirectory;
            }
#endif
            return FileSystem.AppDataDirectory;
        }

        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                    fonts.AddFont("MaterialSymbolsRounded-Outline.ttf", Icons.OutlineFont);
                    fonts.AddFont("MaterialSymbolsRounded-Filled.ttf", Icons.FilledFont);
                });

            // Infraestructura: una sola instancia durante toda la vida de la app.
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(Preferences.Default);
            builder.Services.AddSingleton(AppInfo.Current);
            builder.Services.AddSingleton(Share.Default);
            builder.Services.AddSingleton(Clipboard.Default);
            builder.Services.AddSingleton(FilePicker.Default);
            builder.Services.AddSingleton(FileSystem.Current);
            builder.Services.AddSingleton(SecureStorage.Default);
            builder.Services.AddSingleton(Connectivity.Current);
            // Un único HttpClient para toda la app (handler nativo en Android/iOS); el timeout lo aplica Conexion.
            // Se crea al resolver Conexion por primera vez, nunca en el arranque.
            builder.Services.AddSingleton(sp => new Conexion(new HttpClient(), sp.GetRequiredService<IConnectivity>(),
                sp.GetRequiredService<ILogger<Conexion>>(), Conexion.DefaultServerAddress));
            builder.Services.AddSingleton<IAccountSessionStore, SecureAccountSessionStore>();
            // Singleton a propósito: sesión de cuenta en memoria y renovaciones de token serializadas. Una sola instancia
            // detrás de sus dos interfaces (la pantalla «Cuenta» y los servicios que llaman a la API con la sesión).
            // Antes de cerrar sesión o cambiar de cuenta sale de la sala de estudio con el token aún válido: el servicio de salas
            // se pide con una fábrica (depende de AccountService) y solo en ese momento.
            builder.Services.AddSingleton(sp => new AccountService(sp.GetRequiredService<Conexion>(),
                sp.GetRequiredService<IAccountSessionStore>(), sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<AccountService>>(), () => sp.GetRequiredService<RoomsService>()));
            builder.Services.AddSingleton<IAccountService>(sp => sp.GetRequiredService<AccountService>());
            builder.Services.AddSingleton<IAuthenticatedApiCaller>(sp => sp.GetRequiredService<AccountService>());
            // Singleton a propósito: caché en memoria de amistades y del código de invitación, ligada a la cuenta.
            builder.Services.AddSingleton<IFriendsService, FriendsService>();
            // Singleton a propósito: caché en memoria de lo compartido, la actividad y los perfiles ligada a la cuenta, y un
            // único vaciado de la cola social. Una instancia detrás de sus dos interfaces.
            builder.Services.AddSingleton<SharingService>();
            builder.Services.AddSingleton<ISharingService>(sp => sp.GetRequiredService<SharingService>());
            // Singleton a propósito: caché en memoria de los retos ligada a la cuenta y una única sincronización de
            // contribuciones. Una instancia detrás de sus dos interfaces.
            // Id del dispositivo para las contribuciones, fuera de las copias de seguridad (iOS: archivo excluido de iCloud;
            // Android y Windows: almacén propio de Preferences, excluido en las reglas de copia de Android).
#if IOS
            builder.Services.AddSingleton<IDeviceIdStore, StudyFlow.Platforms.iOS.Helpers.DeviceIdStore>();
#else
            builder.Services.AddSingleton<IDeviceIdStore, PreferencesDeviceIdStore>();
#endif
            builder.Services.AddSingleton<ChallengesService>();
            builder.Services.AddSingleton<IChallengesService>(sp => sp.GetRequiredService<ChallengesService>());
            builder.Services.AddSingleton<IChallengeSignals>(sp => sp.GetRequiredService<ChallengesService>());
            // Los servicios de estudio (creados al arrancar) solo reciben este reenvío: SharingService, ChallengesService,
            // Conexion y su HttpClient se crean la primera vez que llega un aviso, en segundo plano. Los mismos avisos
            // (fin de sesión, apertura y vuelta a primer plano) sincronizan las contribuciones a retos.
            // Singleton a propósito: sigue la sala de estudio en curso (guardada en SQLite), el desfase de reloj y su último
            // estado. StudySessionService solo recibe la compuerta (sin dependencias), para no crear el servicio de salas ni
            // Conexion en el arranque; la recuperación de la sala llega por el mismo aviso de apertura y vuelta a primer plano.
            builder.Services.AddSingleton<ActiveRoomGate>();
            builder.Services.AddSingleton<IActiveRoomGate>(sp => sp.GetRequiredService<ActiveRoomGate>());
            // Salida de sala hecha sin red, pendiente de enviar (ligada a la cuenta).
            builder.Services.AddSingleton<IPendingRoomLeaveStore, PreferencesPendingRoomLeaveStore>();
            builder.Services.AddSingleton<RoomsService>();
            builder.Services.AddSingleton<IRoomsService>(sp => sp.GetRequiredService<RoomsService>());
            // Hoy («Amigos ahora») lo pide perezoso: solo lo crea si ya hay una sala activa (IActiveRoomGate).
            builder.Services.AddSingleton(sp => new Lazy<IRoomsService>(sp.GetRequiredService<IRoomsService>));
            builder.Services.AddSingleton<IRoomSignals>(sp => sp.GetRequiredService<RoomsService>());
            builder.Services.AddSingleton<ISharingSignals>(sp => new DeferredSharingSignals(
                () => sp.GetRequiredService<SharingService>(), sp.GetRequiredService<ILogger<DeferredSharingSignals>>(),
                () => sp.GetRequiredService<IChallengeSignals>(), () => sp.GetRequiredService<IRoomSignals>()));
            builder.Services.AddSingleton(_ => new DBManager(Path.Combine(DatabaseDirectory(), DBManager.FileName)));
            builder.Services.AddSingleton<AchievementEvaluator>();
            builder.Services.AddSingleton<IAchievementService, AchievementService>();
            // Singleton a propósito: guarda el lote de logros reclamado que ninguna pantalla ha mostrado todavía.
            builder.Services.AddSingleton<CelebrationInbox>();
            builder.Services.AddSingleton<IDialogService, DialogService>();
            builder.Services.AddSingleton<INavigationService, ShellNavigationService>();
            // Atajos de teclado (design-system §9): en Windows, KeyboardAccelerator en cada ventana; en el resto, el
            // repartidor sin fuente (nunca salta). Esc → volver es un servicio de respaldo tras la pantalla visible.
            builder.Services.AddSingleton<BackShortcutHandler>();
#if WINDOWS
            builder.Services.AddSingleton<StudyFlow.Platforms.Windows.Helpers.KeyboardShortcutService>();
            builder.Services.AddSingleton<IKeyboardShortcutService>(sp =>
                sp.GetRequiredService<StudyFlow.Platforms.Windows.Helpers.KeyboardShortcutService>());
            builder.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnWindowCreated(window =>
            {
                // Infraestructura de arranque, no un ViewModel: aquí no hay otra forma de llegar al contenedor.
                if (IPlatformApplication.Current?.Services is not { } services) return;
                services.GetRequiredService<StudyFlow.Platforms.Windows.Helpers.KeyboardShortcutService>().Attach(window);
                services.GetRequiredService<BackShortcutHandler>().Start();
            })));
#else
            builder.Services.AddSingleton<IKeyboardShortcutService, KeyboardShortcutDispatcher>();
#endif
            // Singleton a propósito: espera entre envíos de códigos por correo, solo en memoria, entre visitas a las páginas.
            builder.Services.AddSingleton<CodeResendRegistry>();
            builder.Services.AddSingleton<IAccessibilityAnnouncer>(sp =>
                new SemanticScreenReaderAnnouncer(SemanticScreenReader.Default, sp.GetRequiredService<ILogger<SemanticScreenReaderAnnouncer>>()));
            builder.Services.AddSingleton<StudyReminderService>();
            builder.Services.AddSingleton<StudyStatsService>();
            builder.Services.AddSingleton<WelcomeService>();
            // La semana planificada solo se usa en Windows; la tabla es común para que las copias sirvan en todas.
            builder.Services.AddSingleton(sp => new WeekPlanService(sp.GetRequiredService<DBManager>(),
                sp.GetRequiredService<TimeProvider>(), isSupported: OperatingSystem.IsWindows()));
            builder.Services.AddSingleton<WeekPlanSettingsService>();
            builder.Services.AddSingleton<PomodoroSettingsService>();
            builder.Services.AddSingleton<ThemeService>();
            builder.Services.AddSingleton<SoundSettingsService>();
            builder.Services.AddSingleton<AppForeground>();
            // Singleton a propósito: los avisos de la sesión suenan con cualquier pantalla abierta. Lo arranca App.
            builder.Services.AddSingleton<SessionSoundService>();
#if ANDROID
            builder.Services.AddSingleton<IAlertSoundPlatformService, StudyFlow.Platforms.Android.Helpers.AlertSoundPlatformService>();
#elif IOS
            builder.Services.AddSingleton<IAlertSoundPlatformService, StudyFlow.Platforms.iOS.Helpers.AlertSoundPlatformService>();
#elif WINDOWS
            builder.Services.AddSingleton<IAlertSoundPlatformService, StudyFlow.Platforms.Windows.Helpers.AlertSoundPlatformService>();
#else
            builder.Services.AddSingleton<IAlertSoundPlatformService, NoAlertSoundPlatformService>();
#endif
            // Sonido de fondo, música de otras apps y vistas Negro y Hoguera del enfoque: solo Windows; en el resto no se ofrecen.
            // Singleton a propósito: un solo fondo aunque haya varias pantallas de sesión abiertas.
            builder.Services.AddSingleton<BackgroundSoundService>();
            builder.Services.AddSingleton<FocusSettingsService>();
#if WINDOWS
            builder.Services.AddSingleton<IBackgroundSoundPlatformService, StudyFlow.Platforms.Windows.Helpers.BackgroundSoundPlatformService>();
            builder.Services.AddSingleton<IMusicPlayerPlatformService, StudyFlow.Platforms.Windows.Helpers.MusicPlayerPlatformService>();
            builder.Services.AddSingleton<IFocusScreenPlatformService, StudyFlow.Platforms.Windows.Helpers.FocusScreenPlatformService>();
            builder.ConfigureMauiHandlers(handlers => handlers
                .AddHandler<FocusSurface, StudyFlow.Platforms.Windows.Helpers.FocusSurfaceHandler>()
                .AddHandler<CampfireView, StudyFlow.Platforms.Windows.Helpers.CampfireHandler>());
#else
            builder.Services.AddSingleton<IBackgroundSoundPlatformService, NoBackgroundSoundPlatformService>();
            builder.Services.AddSingleton<IMusicPlayerPlatformService, NoMusicPlayerPlatformService>();
            builder.Services.AddSingleton<IFocusScreenPlatformService, NoFocusScreenPlatformService>();
#endif
            // Singleton a propósito: conserva la sesión en curso aunque se salga de SessionPage.
            builder.Services.AddSingleton<StudySessionService>();
#if WINDOWS
            // El panel Compartir de Windows no permite guardar en archivo: «Guardar como» nativo.
            builder.Services.AddSingleton<IFileExportPlatformService, StudyFlow.Platforms.Windows.Helpers.SaveFileExportService>();
            StudyFlow.Platforms.Windows.Helpers.CheckBoxHandlers.RemoveMinWidth();
            StudyFlow.Platforms.Windows.Helpers.FieldHandlers.RemoveTextBoxChrome();
            StudyFlow.Platforms.Windows.Helpers.FieldHandlers.FitComboBoxInField();
            StudyFlow.Platforms.Windows.Helpers.ButtonFocusVisuals.UseBrandRing();
            StudyFlow.Platforms.Windows.Helpers.ShellMenuHandlers.Configure();
#else
            builder.Services.AddSingleton<IFileExportPlatformService, ShareFileExportService>();
#endif
            builder.Services.AddSingleton<DataBackupService>();
#if ANDROID || IOS
            builder.Services.AddSingleton<IHapticService>(sp => new HapticService(HapticFeedback.Default, sp.GetRequiredService<ILogger<HapticService>>()));
#else
            builder.Services.AddSingleton<IHapticService, NoHapticService>();
#endif
            // «Reducir movimiento» del sistema (design-system §13); Mac Catalyst usa el respaldo (siempre anima).
#if ANDROID
            builder.Services.AddSingleton<IReducedMotionService, StudyFlow.Platforms.Android.Helpers.ReducedMotionService>();
#elif IOS
            builder.Services.AddSingleton<IReducedMotionService, StudyFlow.Platforms.iOS.Helpers.ReducedMotionService>();
#elif WINDOWS
            builder.Services.AddSingleton<IReducedMotionService, StudyFlow.Platforms.Windows.Helpers.ReducedMotionService>();
#else
            builder.Services.AddSingleton<IReducedMotionService, NoReducedMotionService>();
#endif
#if ANDROID
            StudyFlow.Platforms.Android.Helpers.FieldHandlers.RemoveUnderline();
            // Share copia los archivos a la caché externa por defecto; en Android 5–9 otras apps con permiso de
            // almacenamiento podrían leer la copia de la BD. Con Internal se quedan en la caché privada (cache-path
            // del FileProvider de MAUI).
            Microsoft.Maui.Storage.FileProvider.TemporaryLocation = Microsoft.Maui.Storage.FileProviderLocation.Internal;
            builder.Services.AddSingleton<IStudyReminderPlatformService, StudyFlow.Platforms.Android.Helpers.StudyReminderPlatformService>();
            builder.Services.AddSingleton<IPomodoroAlertPlatformService, StudyFlow.Platforms.Android.Helpers.PomodoroAlertPlatformService>();
#elif IOS
            builder.Services.AddSingleton<IStudyReminderPlatformService, StudyFlow.Platforms.iOS.Helpers.StudyReminderPlatformService>();
            builder.Services.AddSingleton<IPomodoroAlertPlatformService, StudyFlow.Platforms.iOS.Helpers.PomodoroAlertPlatformService>();
#else
            builder.Services.AddSingleton<IStudyReminderPlatformService, UnsupportedStudyReminderPlatformService>();
            builder.Services.AddSingleton<IPomodoroAlertPlatformService, UnsupportedPomodoroAlertPlatformService>();
#endif

            // Persona del dispositivo (avatar de la cabecera y del menú): Singleton, la comparten las secciones y el Shell.
            builder.Services.AddSingleton<UserAvatarModel>();
            builder.Services.AddTransient<AppShellViewModel>();
            // Páginas y ViewModels: Transient, el estado compartido vive en los servicios.
            builder.Services.AddTransient<MainPage>();
            builder.Services.AddTransient<MainViewModel>();
            builder.Services.AddTransient<WelcomePage>();
            builder.Services.AddTransient<WelcomeViewModel>();
            builder.Services.AddTransient<StudyPlanPage>();
            builder.Services.AddTransient<StudyPlanViewModel>();
            builder.Services.AddTransient<SessionPage>();
            builder.Services.AddTransient<SessionViewModel>();
            builder.Services.AddTransient<ProgressPage>();
            builder.Services.AddTransient<ProgressViewModel>();
            builder.Services.AddTransient<RemindersPage>();
            builder.Services.AddTransient<RemindersViewModel>();
            builder.Services.AddTransient<BackupPage>();
            builder.Services.AddTransient<BackupViewModel>();
            builder.Services.AddTransient<ProfilePage>();
            builder.Services.AddTransient<ProfileViewModel>();
            builder.Services.AddTransient<CustomAchievementPage>();
            builder.Services.AddTransient<CustomAchievementViewModel>();
            builder.Services.AddTransient<AdjustTimePage>();
            builder.Services.AddTransient<AdjustTimeViewModel>();
            builder.Services.AddTransient<AccountPage>();
            builder.Services.AddTransient<AccountViewModel>();
            builder.Services.AddTransient<PasswordResetPage>();
            builder.Services.AddTransient<PasswordResetViewModel>();
            builder.Services.AddTransient<FriendsPage>();
            builder.Services.AddTransient<FriendsViewModel>();
            builder.Services.AddTransient<PrivacyPage>();
            builder.Services.AddTransient<PrivacyViewModel>();
            builder.Services.AddTransient<ActivityPage>();
            builder.Services.AddTransient<ActivityViewModel>();
            builder.Services.AddTransient<FriendProfilePage>();
            builder.Services.AddTransient<FriendProfileViewModel>();
            builder.Services.AddTransient<ChallengesPage>();
            builder.Services.AddTransient<ChallengesViewModel>();
            builder.Services.AddTransient<CreateChallengePage>();
            builder.Services.AddTransient<CreateChallengeViewModel>();
            builder.Services.AddTransient<ChallengeDetailPage>();
            builder.Services.AddTransient<ChallengeDetailViewModel>();
            builder.Services.AddTransient<RoomsPage>();
            builder.Services.AddTransient<RoomsViewModel>();
            builder.Services.AddTransient<RoomPage>();
            builder.Services.AddTransient<RoomViewModel>();

#if DEBUG
            builder.Logging.AddDebug();
#endif
            var app = builder.Build();
            // Restos de exportaciones y copias de ejecuciones anteriores, en segundo plano para no frenar el arranque.
            // Solo borra archivos anteriores al servicio, así que no choca con lo que se comparta en esta ejecución.
            var backup = app.Services.GetRequiredService<DataBackupService>();
            _ = Task.Run(backup.CleanupTemporaryFiles);
            return app;
        }
    }
}
