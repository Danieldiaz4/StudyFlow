# StudyFlow — guía técnica

App nativa multiplataforma para organizar objetivos de estudio, cronometrar sesiones y consultar el progreso
semanal, con una API propia opcional para las funciones sociales.

## Stack

- .NET 10 + .NET MAUI, C# y XAML (sin Blazor). Plataformas: **Android, iOS y Windows**.
- MVVM con clases propias de `Helpers/` (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`).
- BD local: SQLite con `sqlite-net-pcl`, accesible solo desde `Data/DBManager.cs`.
- Backend: API ASP.NET Core (`server/StudyFlow.Api`, Identity + EF Core + SQL Server), accesible solo desde `Data/Conexion.cs`.
- Infraestructura: `infra/main.bicep` (Azure App Service + Azure SQL + Key Vault, sin contraseñas). Pasos en `infra/README.md`.
- Tests: xUnit en `tests/StudyFlow.Tests` (app) y `tests/StudyFlow.Api.Tests` (API).

## Normas de arquitectura

- 1 página = 1 ViewModel. Estructura fija: `Views/`, `ViewModel/`, `Models/`, `Data/` (`DBManager`, `Conexion`),
  `Services/`, `Dialogs/`, `Helpers/`, `Platforms/<OS>/Helpers/`.
- Sin lógica en code-behind; sin `async void` (salvo eventos), `.Result` ni `.Wait()`.
- Rendimiento según la guía oficial de .NET MAUI: bindings compilados (`x:DataType`), `CollectionView` virtualizado,
  async de extremo a extremo y DI con constructores ligeros.
- Si no compila o fallan los tests, el cambio no está terminado.

## Comandos

```powershell
dotnet workload restore
dotnet restore StudyFlow.slnx
dotnet build StudyFlow.csproj -f net10.0-windows10.0.19041.0   # verificación rápida
dotnet build StudyFlow.csproj -f net10.0-android
dotnet test tests/StudyFlow.Tests/StudyFlow.Tests.csproj
dotnet test tests/StudyFlow.Api.Tests/StudyFlow.Api.Tests.csproj   # STUDYFLOW_SQLSERVER_TESTS=1 para los de SQL Server
```

iOS necesita un Mac emparejado con Xcode.

## Contexto del proyecto

App nativa multiplataforma para organizar objetivos de estudio, cronometrar
sesiones y consultar el progreso semanal. Funciona **sin conexión**: los datos
viven en SQLite (`studyflow.db3`, en `FileSystem.AppDataDirectory`).

**Funciones**
- Temas y objetivos con duración estimada, prioridad y estado; editar, completar y archivar.
- Sesiones de estudio con temporizador (iniciar, pausar, reanudar), duración y nota opcional.
- Historial de sesiones por objetivo.
- Progreso: minutos y sesiones de la semana, objetivos pendientes y actividad diaria de lunes a domingo.
- Hasta 6 recordatorios, cada uno con hora y días de la semana, en Android e iOS con APIs nativas.
- Tema claro/oscuro según el sistema o elegido en Tú → Ajustes (`Services/ThemeService`, en Preferences; `App` lo aplica con `UserAppTheme`).

**Arquitectura actual**
```text
Views (XAML) ── binding/commands ──> ViewModel ──┬──> DBManager ──> SQLite local
                                                 ├──> StudySessionService (sesión en curso, Singleton)
                                                 ├──> IDialogService / INavigationService
                                                 └──> StudyReminderService ──> IStudyReminderPlatformService
                                                                                  ├── Android AlarmManager/NotificationManager
                                                                                  └── iOS UNUserNotificationCenter
```
- Navegación (front-end v2, `docs/design-system.md` v2):
  - **Pestañas:** Hoy (`MainPage`), Plan (`StudyPlanPage`), Juntos y Progreso (`ProgressPage`), en un `FlyoutItem` de Shell.
    En móvil van en la barra inferior.
  - **Windows:** menú lateral fijo de 232; por debajo de 1008, solo iconos (72). Lo decide `AppShell` con `Window.SizeChanged`.
  - **Tú:** `ProfilePage`, ruta `tu`, se abre desde el avatar de la cabecera.
  - **Rutas:** en `Services/AppRoutes`. `//inicio` es alias de `//hoy`.
  - **Menú lateral y Tú:** `AppShell.OnNavigating` (solo escritorio) usa `AppRoutes.MenuDestination`: Tú se cierra al pulsar una sección
    y pulsar la actual vuelve a su raíz. Toda página de detalle nueva lleva `views:BackTitleView.IsAttached="{OnPlatform Default=False, WinUI=True}"`.
  - **Juntos:** un `Tab` con `ActivityPage`, `RoomsPage`, `ChallengesPage` y `FriendsPage`. En Windows, Shell no dibuja
    estas subpestañas; las dibujan `Views/TogetherTabsView` y `ViewModel/TogetherTabsModel` (`OnPlatform WinUI`).
  - **Juntos sin cuenta:** `TogetherWelcomeView` muestra la invitación y una vista previa decorativa con datos de ejemplo
    (`Views/Together{Activity,Rooms,Challenges,Friends}Preview`, según `TogetherPreviewKind`). Se crea solo si hace falta.
  - **Rutas de detalle:** `SessionPage` (recibe el objetivo con `IQueryAttributable`) y `RemindersPage`.
  - **Logros en Tú:** `Views/AchievementShowcaseView` (mismo `ProfileViewModel`): destacados, los dos más cercanos y una fila por familia. Cada
    fila es un `AchievementGroup`; el detalle, con las acciones, se abre debajo de la fila pulsada y solo hay uno abierto. Los `AchievementItem`
    se conservan entre cargas (`Update`). El símbolo es `Helpers/AchievementBadgeView` (un `GraphicsView`: familia, nivel y bloqueado), también en
    los avisos, la actividad y el perfil de un amigo. `PairLayout` y `TileRowLayout` deciden si el nombre va al lado o encima.
  - **Añadir un logro:** `AchievementCatalog.All` (dentro de su familia, de menor a mayor), subir `AchievementCatalog.Version` y añadir el
    identificador a `server/StudyFlow.Api/Services/AchievementIds.cs`. La API va antes que la app: rechaza los que no conoce.
  - **Logros propios:** `CustomAchievementPage`/`CustomAchievementViewModel` (ruta `logro-propio`) → `DBManager`; tabla `CustomAchievement`
    (esquema v15, en las copias). Cuentan las sesiones empezadas desde `CreatedAtUtc`, con tema o sin él (`AchievementEvaluator.EvaluateCustom`).
    Máximo 10 pendientes; conseguido, solo se borra. Nunca van en `AchievementCatalog`, `AchievementUnlock` ni `ISharingSignals`: no se
    comparten ni se destacan. En los avisos viajan aparte, en `CelebrationBatch.Custom`. Símbolo en círculo (`AchievementBadgeView.IsCircle`), elegido entre `CustomAchievement.Icons` o el de la familia.
    El detalle de cualquier logro se lleva a la vista al abrirse (`Helpers/ScrollIntoViewBehavior`).
  - **Bienvenida:** `WelcomePage`/`WelcomeViewModel` → `WelcomeService` (Singleton). La abre `MainViewModel` si no hay temas
    ni objetivos y no existe la marca `welcome.completed` en Preferences (`studyflow.device`, fuera de las copias). Reutiliza
    `StudyPlanViewModel`/`GoalFormView` para el objetivo.
  - **Fin de sesión:** `SessionPage` pasa a un resumen (`Views/SessionSummaryView`, mismo `SessionViewModel`). El «antes»
    se deduce con `StudyStatsService.GetSessionSummary`, restando la sesión recién guardada.
  - **Ajustar tiempo:** tras 4 h seguidas en marcha (con duración elegida, 1 h después de cumplirse si es más tarde),
    `StudySessionService.MayBeForgotten` hace que Hoy y Sesión pregunten «¿Se te olvidó parar?» (`ViewModel/ForgottenSessionModel`,
    `Views/ForgottenSessionView`). Nunca se para sola. `AdjustTimePage`/`AdjustTimeViewModel` (ruta `ajustar-tiempo`) termina la sesión con
    el tiempo indicado o corrige una del historial; solo se puede reducir. La hora de fin solo se ofrece en la sesión en curso, en Libre y sin pausas: día en un `Picker` y hora escrita en Windows (`EndTimeText`)
    o con el `TimePicker` nativo en móvil.
    Las filas del historial llevan «•••» (`ISessionHistoryHost`, `SessionHistoryActions`): corregir o borrar. Los logros conseguidos se conservan.
  - **`DatePicker` en Windows:** no interpreta un `Format` con literales («d 'de' MMMM» repite el día). Sin `Format`, usa la fecha corta.
  - **Descansos en Libre:** `StudySessionService.StartBreakAsync`/`BreakRemaining` (en memoria) y `Views/SessionBreakView`; se proponen a los 40 min seguidos.
  - **Duración en Libre:** `StudySessionService.FreeMinutes` (0 = sin límite; 25, 50, 90 u otra hasta 480; se recuerda en
    `PomodoroSettingsService` y se guarda en `ActiveStudySession`, esquema v12). El reloj hace cuenta atrás y, al cumplirse, la sesión
    sigue: tiempo extra («+02:15») y todo cuenta como estudiado. Con duración no se propone el descanso de los 40 min.
  - **Hoy en Windows (calendario y semana):** `MainViewModel.WeekPlan` (`ViewModel/WeekPlanModel`) solo existe si `WeekPlanService.IsSupported`.
    Entonces `MainPage` cambia su contenido por `Views/TodayWeekView`; Android e iOS no la crean ni consultan. Dentro, el selector Mes | Semana
    (`WeekPlanSettingsService`; por defecto, Mes) crea cada vista al elegirla. Semana: `Views/TodayWeekDaysView` con `Helpers/WeekDaysLayout`
    (columnas o lista). Mes: `Views/TodayMonthView` y `ViewModel/MonthPlanModel`; `Views/MonthCalendarView` es un solo dibujo
    (`MonthCalendarDrawable`) con un botón transparente por día. Las reglas y los cambios siguen en `WeekPlanModel`. Se planifica hasta
    `WeekPlanService.LastDay` (fin del mes que viene). Tabla `StudyBlocks` (esquema v13, común y en las copias). Si un bloque está hecho se
    calcula con las sesiones (`WeekPlanService.Fill`), nunca se guarda. El marcapáginas ámbar es solo del siguiente paso.
  - **Minutos de un bloque en la sesión:** `SessionViewModel.MinutesParameter`, con parámetros de un solo uso. No cambia la duración ni el modo recordados.
  - **Tareas de la sesión:** `ViewModel/SessionTasksModel` y `Views/SessionTasksView`; tabla `SessionTasks` (esquema v11). Las hechas se ligan a la
    sesión en `DBManager.FinishActiveSessionAsync`; las demás siguen abiertas en el objetivo.
  - **Sombras que cambian con el estado:** usar `NoShadow`, nunca `x:Null`. En Windows, pasar de null a una sombra puede lanzar una
    `COMException` en plena notificación (al finalizar una sesión salía «No se pudo guardar» con la sesión ya guardada).
  - **Ventana baja:** `SessionTimerView` calcula el diámetro del anillo con el alto de la ventana. Mínimo de la ventana: 480×480 (`AdaptiveBreakpoints`).
  - **Modo enfoque:** `SessionPage` muestra `Views/SessionFocusView` (mismo `SessionViewModel`, creada bajo demanda),
    en columna o lado a lado según la altura. En el descanso Pomodoro la página pone su fondo (`UpdateBreakTint`).
  - **Vistas del enfoque (solo Windows):** `SessionViewModel.Scene` (Reloj, Negro, Hoguera; se recuerda en `FocusSettingsService`).
    Negro y Hoguera usan `Views/SessionSceneView` sobre `Helpers/FocusSurface` (actividad, puntero oculto y foco). `SessionPage` pide y suelta
    la pantalla completa y la petición de energía a `IFocusScreenPlatformService`. En un descanso de Libre se ve el reloj. En Android e
    iOS, `IsSupported` es falso y no se enseña el selector.
  - **Hoguera:** `Helpers/CampfireView` → `Platforms/Windows/Helpers/CampfireHandler`: `CampfireScene` pinta una vez suelo, piedras y leña, y
    `FireSimulation` simula el fuego en segundo plano a 30 fps. Con «reducir movimiento» queda fija, salvo que se pulse «Animar el fuego»
    (`FocusSettingsService.AnimateCampfire`): es la única excepción a esa regla.
  - **Sonido de fondo (solo Windows):** `ViewModel/BackgroundSoundModel` y `Views/SessionBackgroundSoundView` (también en el enfoque) → `Services/BackgroundSoundService`
    (Singleton; suena solo con una pantalla de sesión abierta y en marcha, baja antes de cada aviso) → `IBackgroundSoundPlatformService`.
    Lluvia y Naturaleza las genera `AmbientSoundGenerator` mientras suenan, sin grabaciones. Ajustes en `SoundSettingsService`.
  - **Música de otras apps (solo Windows):** `ViewModel/MusicPlayerModel` y `Views/SessionMusicPlayerView` (bajo el sonido de fondo) → `IMusicPlayerPlatformService.Watch`
    (controles multimedia de Windows; el que esté sonando, `MusicPlayerState.Choose`; por eventos y solo con la pantalla visible). Los títulos nunca se guardan ni van al registro.
- Componentes adaptativos y visuales en `Helpers/`:
  - **Layout:** `AdaptiveBreakpoints` (compacto < 600, medio 600–1007, expandido ≥ 1008), `AdaptiveColumns`, `SplitLayout`,
    `ContentColumn` y `AdaptiveStates`.
  - **Visuales:** `AvatarView` con `ViewModel/UserAvatarModel` (Singleton; color por hash del Id público, nunca del correo),
    `SegmentedBarView`, `OfflineBannerView`, `EmptyStateView` y `FriendInvitePanel`.
  - **Mapa de actividad (Progreso):** `StudyHeatmapView`, un solo `GraphicsView` con 53 semanas (26 por debajo de 500 de ancho).
    Modelo puro en `Services/StudyHeatmap` (umbrales de 15, 30 y 60 min); datos de `StudyStatsService.GetProgressStatsAsync`.
  - **Movimiento:** `IReducedMotionService`, `Motion` y `MotionPolicy`. Con «reducir movimiento» activo no se anima nada.
  - **Atajos de teclado en Windows:** `IKeyboardShortcutService` (Espacio, Ctrl+N, Esc, F para el modo enfoque, y
    Ctrl+P y Ctrl+R en Sesión: solo pausar y solo reanudar, nunca alternan, también al escribir la nota).
  - **Menú lateral de Windows:** `Platforms/Windows/Helpers/ShellMenuHandlers`. También hace que el título de la ventana
    (`AppTitle`) siga el tema, que por sí solo no lo hace.
  - **Regla (Android 15+, edge-to-edge):** las barras del sistema muestran el `BackgroundColor` de la **página**; bajo Shell,
    `SafeAreaEdges` no lo cambia. Para teñirlas, color explícito en la página y recálculo en `RequestedThemeChanged`
    (restaurar el `AppThemeBinding` deja colores viejos).
  - **Campos:** el aspecto lo da el `Border` con estilo `Field`. Los handlers quitan el adorno nativo de la `Entry`
    (`Platforms/Android/Helpers/FieldHandlers`: subrayado; `Platforms/Windows/Helpers/FieldHandlers`: borde y fondo del
    `TextBox` y del `ComboBox` de `Picker`, con `Title` como texto de ejemplo). Cada `Field` con `Entry` o `Picker` lleva un `DataTrigger` `IsFocused` (borde Brand de 2), único indicador de foco en Windows.
  - **Regla:** en los `Style` compartidos, los `AdaptiveTrigger` van en `helpers:AdaptiveStates.Groups`, nunca en
    `VisualStateManager.VisualStateGroups`. MAUI comparte los disparadores entre elementos y solo funcionaría el primero.
- ViewModels (uno por página, Transient): `MainViewModel`, `StudyPlanViewModel`, `SessionViewModel`, `ProgressViewModel`,
  `RemindersViewModel`, `CustomAchievementViewModel`, `AdjustTimeViewModel`;
  heredan de `ViewModel/BaseViewModel` (`IsBusy`, `HasError`/`ErrorMessage`).
- Modelos: `StudyTopic`, `StudyGoal`, `StudySession`, `StudyReminder`, `StudyBlock`, `CustomAchievement`; `TopicGroup` para la lista agrupada de Plan.
- `Data/DBManager.cs`: crea las tablas de forma perezosa y segura ante concurrencia
  y centraliza las consultas (`ConfigureAwait(false)`).
- `Data/Conexion.cs`: llamadas a la API de cuentas (`server/StudyFlow.Api`, ASP.NET Core + Identity + EF Core SQL Server;
  tests en `tests/StudyFlow.Api.Tests`). La dirección sale de la propiedad MSBuild `ApiBaseUrl` (`BuildApiConfig`, generado al compilar): sin valor, Debug usa `https://localhost:7180` y Release no tiene servidor.
- Cuentas opcionales: `AccountPage`/`AccountViewModel` → `Services/AccountService.cs` (`IAccountService`) → `Conexion`.
  La sesión vive en `SecureStorage` (`IAccountSessionStore`), fuera de SQLite; el historial nunca se sube.
- Amigos (con cuenta): `FriendsPage`/`FriendsViewModel` → `Services/FriendsService.cs` (`IFriendsService`, Singleton con caché
  solo en memoria ligada a la cuenta) → `Conexion`. `AccountService` implementa también `IAuthenticatedApiCaller`
  (llamadas autenticadas con renovación de token y evento `AccountChanged`).
- Compartir logros (etapa 3, con cuenta): `ActivityPage`/`ActivityViewModel` y `FriendProfilePage`/`FriendProfileViewModel`
  → `Services/SharingService.cs` (`ISharingService`, Singleton) → `Conexion`. Cola sin conexión en SQLite (`SocialOutboxEntry`,
  esquema v9, fuera de las copias); compartir automático vía `ISharingSignals`. Contrato en `docs/StudyFlow-Social-Etapa-3-Contrato.md`.
- Retos cooperativos (etapa 4, con cuenta): `ChallengesPage`, `CreateChallengePage` y `ChallengeDetailPage` con sus ViewModels
  → `Services/ChallengesService.cs` (`IChallengesService`, Singleton con caché en memoria) → `Conexion`. Las contribuciones
  se derivan de `StudySessions` (sin migración) y se sincronizan por dispositivo (`IDeviceIdStore`, fuera de las copias)
  vía `IChallengeSignals`. Contrato en `docs/StudyFlow-Social-Etapa-4-Contrato.md`.
- Salas de estudio (etapa 5, con cuenta): `RoomsPage`/`RoomsViewModel` y `RoomPage`/`RoomViewModel` → `Services/RoomsService.cs`
  (`IRoomsService`, Singleton) → `Conexion`.
  - **Sincronización:** consultas HTTP cada 5 s con la pantalla visible, sin SignalR ni WebSocket. La fase se deriva de
    `Models/RoomPlan.cs` y de los tramos del servidor, con el desfase de reloj corregido.
  - **Tiempo propio:** solo en local, en `ActiveRoomSession` (esquema v10, fuera de las copias). Al terminar se guarda
    como `StudySession`.
  - **Una sesión cada vez:** `IActiveRoomGate` impide una sesión local con sala activa. Las salidas sin red quedan
    pendientes (`IPendingRoomLeaveStore`) y `IAccountSignOutHook` sale de la sala al cerrar sesión.
  - Contrato en `docs/StudyFlow-Social-Etapa-5-Contrato.md`.
- `Services/StudySessionService.cs`: cronómetro y nota de la sesión en curso (usa `TimeProvider`), guardados en SQLite (`ActiveStudySession`) para recuperarlos si el sistema cierra la app.
  `AnnounceFinishedSessionAsync` es el punto común de avisos al terminar una sesión (logros, compartir y retos), también desde las salas.
- Sonido de los avisos: `Services/SessionSoundService.cs` (Singleton, lo arranca `App`) espera con `TimeProvider` hasta
  `StudySessionService.NextAlertAt` (fin de la duración, cambio de bloque o fin del descanso) en tramos de 10 s, porque los
  temporizadores no cuentan el tiempo suspendido; con más de 12 s de retraso no suena. Reproduce con `Helpers/IAlertSoundPlatformService`
  (nativo en `Platforms/<OS>/Helpers/`). En Windows suena también minimizada; en móvil, solo en primer plano (`AppForeground`): en
  segundo plano avisa la notificación, que en primer plano Android publica en silencio. Tono y volumen en `SoundSettingsService`
  (Tú → Ajustes). Los `Resources/Raw/alert_*.wav` y `session_*.wav` (confirman pausar y reanudar, solo en Negro) se generan con `node tools/sounds/generate.mjs`.
- Textos de la UI en `Resources/Strings/AppResources.resx` (español, neutro) y `AppResources.en.resx` (inglés). En XAML se
  usan con `x:Static` y en C# con `AppResources.X`. La clase se genera al compilar y los tests fijan la cultura `es-ES`.
- Esquema SQLite versionado con `PRAGMA user_version` (`DBManager.SchemaVersion`, migraciones en `Migrate`).
- `Services/StudyReminderService.cs`: recordatorios en la tabla `StudyReminder` (máximo 6). Los convierte en un aviso
  por día y delega en `Helpers/IStudyReminderPlatformService` (implementado en `Platforms/Android|iOS/Helpers/`).
- `Dialogs/IDialogService.cs` y `Services/INavigationService.cs`: diálogos y navegación fuera de los ViewModels.
- Tests: `tests/StudyFlow.Tests` (xUnit v3, fakes a mano).

**Decisiones y límites**
- Las fechas de sesión se guardan en UTC; las estadísticas se agrupan por la fecha local.
- Recordatorios en Android: una alarma puntual por recordatorio y día (exacta si hay permiso). Se reprograma al
  sonar, al reiniciar, al cambiar la hora o la zona y al abrir la app. iOS usa un disparador de calendario semanal
  por día. El permiso de notificaciones se pide solo al activar o guardar un recordatorio.
- Hay cuentas opcionales, amistades por código de invitación, bloqueo, reportes, privacidad, eliminación de cuenta y recuperación de la contraseña y confirmación de correo por código, enviados con SMTP (MailKit) (etapa 2, tramos A a D del roadmap social), logros compartidos con reacciones (etapa 3), retos cooperativos (etapa 4) y salas de estudio con Pomodoro compartido (etapa 5). Las etapas 4 y 5 no se han probado a mano. La API aún no está desplegada (destino: Azure
  App Service + Azure SQL). No hay sincronización del historial; la sincronización con ASP.NET Core se añadirá
  sin que el backend sea obligatorio para usar la app.

**Pendiente / mejoras futuras**
- Desplegar la API en Azure (`infra/`) y poner su URL como valor de `ApiBaseUrl` para Release en `StudyFlow.csproj`.
- CI/CD con GitHub Actions.
- Sincronización opcional con la API para usar varios dispositivos.

---

Instrucciones de trabajo locales (no versionadas):

@AGENTS.md
