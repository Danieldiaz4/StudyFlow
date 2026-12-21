# StudyFlow

StudyFlow es una app nativa multiplataforma hecha con .NET MAUI para organizar objetivos de estudio, cronometrar sesiones y consultar el progreso semanal. Los datos se guardan en SQLite en el dispositivo, por lo que las funciones principales trabajan sin conexión.

## Funciones

- En la primera apertura sin temas ni objetivos, una bienvenida opcional permite crear el primer objetivo, fijar una meta semanal sugerida de 150 minutos y abrir Sesión. Se puede saltar cualquier paso. La decisión se guarda en el dispositivo.
- Con una sesión iniciada, «Enfoque» centra el cronómetro y oculta la nota, el historial y la navegación. En Windows, F alterna el modo y Esc permite salir. El fondo cambia durante el descanso Pomodoro, también detrás de las barras del sistema en Android. Si falta altura (el móvil en horizontal), el reloj se coloca a la izquierda y los controles a la derecha. La pantalla se mantiene encendida mientras el reloj corre en primer plano.
- Progreso incluye un mapa de las últimas 53 semanas. En espacios estrechos se muestran las últimas 26 y el resumen sigue cubriendo las 53. Toca un día o pasa el ratón para consultar su fecha y minutos.

- Crear temas y objetivos con duración estimada y prioridad.
- Editar, completar y archivar objetivos. Cada objetivo muestra su estado: por empezar, en progreso (desde su primera sesión), completado o archivado.
- Iniciar, pausar y reanudar sesiones; guardar su duración y una nota opcional.
- Al finalizar, Sesión pasa a un resumen: minutos de la sesión, el anillo de la meta semanal llenándose desde el valor anterior, la racha (con «+1» si es lo primero que se estudia hoy), el progreso del objetivo y los logros nuevos. «Hecho» (o Esc, o atrás) vuelve atrás y «Otra sesión» empieza otra con el mismo objetivo. Si las estadísticas fallan, el resumen muestra solo los minutos.
- Modo Pomodoro en Sesión: bloques de estudio y descanso configurables (25/5 por defecto) que se alternan solos, con cuenta atrás, contador de bloques y aviso con una notificación local al cambiar de fase (Android e iOS). Solo cuenta como estudiado el tiempo de los bloques de estudio.
- Recuperar la sesión en curso (objetivo, cronómetro y nota) aunque el sistema cierre la app, con acceso directo desde Hoy.
- Consultar el historial de sesiones de cada objetivo.
- Hoy (antes Inicio) con saludo, minutos de hoy, racha de días, sesión en curso con su tiempo en vivo y el siguiente objetivo sugerido; sin objetivos muestra una bienvenida que abre el formulario de Plan.
- Ver el progreso de cada objetivo (minutos estudiados frente a estimados) en Plan, en Hoy y en el anillo de la sesión.
- Ver minutos y sesiones de la semana, objetivos pendientes, racha y un gráfico diario con el día de hoy destacado.
- Recorrer las semanas anteriores en Progreso (← →, hasta la de la primera sesión), con la comparación frente a la semana anterior (en la semana en curso, hasta el mismo día de la semana), el reparto de minutos por tema y las metas que había fijadas esa semana.
- Fijar una meta semanal de minutos para todos los temas y, si se quiere, otra por tema (desde Plan). Hoy muestra la meta global y Progreso todas, con lo que falta para cumplirlas.
- Crear hasta 6 recordatorios, cada uno con su hora y sus días de la semana (pantalla Recordatorios, desde Tú → Ajustes). Los avisos llegan en Android e iOS y se programan con APIs nativas.
- Consultar «Tú» (el avatar de la cabecera en móvil o la tarjeta del pie del menú en escritorio): alias local opcional, catálogo de 12 logros y vitrina ordenable de hasta tres logros desbloqueados. No requiere cuenta ni conexión.
- Reconocer sesiones, días de estudio, constancia, regreso, metas y horas acumuladas. Los logros nuevos se agrupan en un banner que se puede cerrar; los históricos se reconocen sin celebraciones masivas.
- Crear una cuenta opcional con correo y contraseña, entrar y cerrar sesión desde Tú → Ajustes → «Cuenta». La app funciona igual sin cuenta, sin conexión y con el servidor caído; el historial, los objetivos y las notas se quedan en el dispositivo y no se suben. Necesita la API de `server/StudyFlow.Api`, que todavía no está desplegada: en una compilación Release la pantalla avisa de que las cuentas no están disponibles.
- Con sesión iniciada, añadir amigos desde la pestaña Juntos → «Amigos»: crear un código de invitación (8 caracteres, válido 7 días, revocable), copiarlo o compartirlo, enviar una solicitud con el código de otra persona, aceptar, rechazar o cancelar solicitudes y eliminar amistades. Requiere conexión con la API; los amigos solo ven el nombre visible, nunca el correo ni el historial.
- Con sesión iniciada, compartir logros con los amigos desde Tú (cada logro desbloqueado muestra si está sin compartir, pendiente de enviar o compartido, y se puede compartir o retirar), ver la «Actividad» de los amigos (Juntos) (logros y metas semanales cumplidas, paginada) con cuatro reacciones de ánimo (Aplauso, Ánimo, Fuego y Fiesta; una por persona y publicación) y abrir el perfil de un amigo con su vitrina y sus logros compartidos. Por defecto no se publica nada; en «Privacidad» se puede activar el compartir automático de los logros nuevos y de las metas semanales cumplidas. Sin conexión, lo compartido queda pendiente y se envía al recuperarla.
- Adaptar colores al tema claro u oscuro del sistema, con un sistema visual propio (tokens de color, iconos Material Symbols, chips de prioridad y estado).
- Interfaz en español o inglés según el idioma del sistema (español si el sistema usa otro idioma). Fechas y números siguen la cultura del sistema.

## Requisitos y ejecución

- .NET SDK 10 y workload de .NET MAUI.
- Visual Studio 2022/2026 con el workload de .NET MAUI, o un entorno configurado para el destino elegido.
- Para iOS se necesita además un Mac con Xcode para compilar y ejecutar.

Desde Visual Studio, abre `StudyFlow.slnx`, restaura NuGet y selecciona el destino deseado. Por CLI:

```powershell
dotnet workload restore
dotnet restore StudyFlow.slnx
dotnet build StudyFlow.csproj -f net10.0-windows10.0.19041.0
dotnet test tests/StudyFlow.Tests/StudyFlow.Tests.csproj
```

Para ejecutar en un dispositivo, selecciónalo como destino de inicio en Visual Studio. En Android e iOS, StudyFlow solicita permiso para notificaciones solo cuando se activa o se guarda un recordatorio, o se empieza una sesión Pomodoro. La entrega y hora de los avisos quedan sujetas a los permisos y restricciones de ahorro de energía del sistema operativo.

### Ejecutar la API en local

La app funciona sin la API. Solo la necesitan las funciones con cuenta: amigos, actividad, retos y salas. La API es un
proyecto aparte (`server/StudyFlow.Api`, ASP.NET Core + SQL Server) y no hace falta ninguna cuenta de Azure para probarla:
el repositorio ya trae la configuración de desarrollo (`appsettings.Development.json`).

**Requisitos:** .NET SDK 10 y SQL Server LocalDB (se instala con Visual Studio en Windows).

```powershell
dotnet dev-certs https --trust
sqllocaldb start MSSQLLocalDB
dotnet run --project server/StudyFlow.Api/StudyFlow.Api.csproj --launch-profile https
```

- Escucha en `https://localhost:7180`, la dirección que usa la app compilada en **Debug**. Con la API en marcha, ejecuta
  la app en Windows y crea una cuenta desde **Tú** → **Cuenta**.
- Al arrancar crea la base `StudyFlowDev` en LocalDB y aplica las migraciones; no hay que preparar nada más.
- La clave JWT de `appsettings.Development.json` es pública y **solo de desarrollo**: la API se niega a arrancar con
  ella fuera de `Development`.
- Comprobación rápida: `https://localhost:7180/health` responde `Healthy`.
- En macOS o Linux no hay LocalDB: usa SQL Server en Docker y cambia `ConnectionStrings:Default` con
  `dotnet user-secrets` o con la variable de entorno `ConnectionStrings__Default`.
- Desde un emulador o un móvil, `localhost` no es tu PC y el certificado de desarrollo no es de confianza. Para probar las
  funciones con cuenta en local, usa la app en Windows.

**Elegir el servidor al compilar.** La dirección de la API sale de la propiedad MSBuild `ApiBaseUrl`. Sin valor, Debug
usa `https://localhost:7180/` y Release no tiene servidor, así que las funciones con cuenta muestran que no están
disponibles. Para apuntar a otra API, por ejemplo tu propio despliegue:

```powershell
dotnet build StudyFlow.csproj -f net10.0-android -c Release -p:ApiBaseUrl=https://mi-api.azurewebsites.net/
```

Solo se acepta HTTPS; con otra dirección la compilación falla. También sirve en Debug, por ejemplo para probar desde un
emulador contra una API desplegada.

Más detalles de la API en [server/StudyFlow.Api/README.md](server/StudyFlow.Api/README.md). Para desplegar tu propia
copia en Azure, sigue [infra/README.md](infra/README.md).

## Arquitectura

La app sigue MVVM con una página por ViewModel. Las páginas reciben su ViewModel por constructor (inyección de dependencias) y solo reenvían el ciclo de vida (`OnAppearing` → `InitializeAsync`).

**Textos e idiomas.** Todos los textos de la UI están en `Resources/Strings/AppResources.resx` (español, idioma neutro) y `AppResources.en.resx` (inglés, ensamblado satélite), como recomienda la [guía de localización de .NET MAUI](https://learn.microsoft.com/dotnet/maui/fundamentals/localization?view=net-maui-10.0).
- **XAML:** los textos fijos usan `{x:Static res:AppResources.Clave}`, que se resuelve una vez y sin binding.
- **ViewModels y servicios:** leen `AppResources.Clave`, con `string.Format(CultureInfo.CurrentCulture, …)` para los textos con valores. Las fechas usan los patrones `Common_Date*Format`.
- **Generación:** la clase `AppResources` se genera al compilar (`obj/`), sin `Designer.cs` en el repositorio. En Windows se genera antes de la precompilación de WinUI (target `GenerateAppResourcesBeforeWinUIXaml`).
- **Claves:** `Prefijo_Nombre`, donde el prefijo es la página o la clase (`Progress_…`, `RoomMessages_…`) o `Common_` para los textos compartidos.
- **Tests:** se ejecutan con cultura `es-ES` (`xunit.runner.json`). `AppResourcesTests` comprueba que cada clave tenga traducción al inglés con los mismos marcadores `{n}`.
- **iOS y Mac Catalyst:** declaran los idiomas en `CFBundleLocalizations`.
- **Lo que no se traduce:** el registro (`ILogger`), las excepciones internas y los mensajes de error que devuelve la API.

```text
Views (XAML, bindings compilados) ──> ViewModel ──┬──> DBManager ──> SQLite local
                                                  ├──> StudySessionService (sesión en curso, Singleton) ──> IPomodoroAlertPlatformService
                                                  ├──> PomodoroSettingsService (modo y bloques, IPreferences)
                                                  ├──> StudyStatsService (hoy, racha, semana y metas semanales)
                                                  ├──> IDialogService / INavigationService
                                                  └──> StudyReminderService ──> IStudyReminderPlatformService
                                                                                   ├── Android AlarmManager/NotificationManager
                                                                                   └── iOS UNUserNotificationCenter
```

- `Views/`: secciones de Shell en un `FlyoutItem` (barra inferior en móvil; en Windows, menú lateral fijo de 232, solo con iconos a 72 por debajo de 1008 de ancho, con la tarjeta de la persona al pie): Hoy (`MainPage`, ruta `//hoy`; `//inicio` es un alias en `Services/AppRoutes`), Plan (`StudyPlanPage`), Juntos (un `Tab` con pestañas superiores: `ActivityPage`, `RoomsPage`, `ChallengesPage` y `FriendsPage`; sin cuenta muestran `TogetherWelcomeView`. En escritorio, donde Shell no dibuja esas pestañas, cada página muestra `Views/TogetherTabsView` con su `TogetherTabsModel`) y Progreso (`ProgressPage`). El avatar de la cabecera (`Helpers/AvatarView`, datos en el Singleton `ViewModel/UserAvatarModel`) abre Tú (`ProfilePage`, ruta `tu`: perfil, vitrina, logros y Ajustes). `SessionPage`, `RemindersPage` y las demás son rutas de detalle.
- `ViewModel/`: `MainViewModel`, `StudyPlanViewModel`, `SessionViewModel`, `ProgressViewModel` y `RemindersViewModel`, con los estados `IsBusy`, `IsEmpty` y `HasError`/`ErrorMessage` de `BaseViewModel`.
- `Models/`: temas, objetivos, sesiones, `ActiveStudySession` (la sesión en curso) `WeeklyGoal` (meta semanal global o de un tema), `WeeklyGoalHistory` (desde qué semana rige cada meta) y `StudyReminder` (hora, días y si está activo); `TopicGroup` agrupa los objetivos de un tema en la lista de Plan.
- `Data/`: `DBManager` inicializa SQLite, aplica las migraciones versionadas (`PRAGMA user_version`) y centraliza las consultas; `Conexion` es la única clase que llama a la API (solo HTTPS, tiempo de espera de 15 s, errores tipados con `ApiException`, JSON generado en compilación).
- Cuentas (opcionales): `AccountPage`/`AccountViewModel` (ruta de detalle «cuenta», con entrada desde el perfil) → `IAccountService` → `Conexion`. `AccountService` valida en local, guarda la sesión mediante `IAccountSessionStore` (`SecureStorage`), renueva el token de acceso y revoca en segundo plano. No toca SQLite.
- Privacidad (con cuenta): `PrivacyPage`/`PrivacyViewModel` (ruta de detalle «privacidad», con entrada desde Cuenta) → `IFriendsService` (bloqueos, reportes, privacidad; misma caché en memoria) e `IAccountService.DeleteAccountAsync`. En la API, `SafetyService` (bloqueos y reportes) y `AccountService` (privacidad y borrado en una transacción), migración `SocialSafety`.
- Amigos (con cuenta): `FriendsPage`/`FriendsViewModel` (ruta de detalle «amigos», con entrada desde el perfil solo con sesión) → `IFriendsService` → `Conexion`. `FriendsService` (Singleton) conserva en memoria la última lista y el código recién creado, ligados a la cuenta, y los vacía cuando `IAuthenticatedApiCaller` (implementado por `AccountService`) avisa de un cambio de cuenta. No toca SQLite.
- Compartir logros (con cuenta): `ActivityPage`/`ActivityViewModel` (pestaña Juntos, ruta `//juntos/actividad`) y `FriendProfilePage`/`FriendProfileViewModel` (ruta «perfil-amigo», desde Amigos o la actividad) → `ISharingService` → `Conexion`. `SharingService` (Singleton) guarda las publicaciones y retiradas pendientes en la tabla SQLite `SocialOutboxEntry` (esquema v9, ligada a la cuenta, fuera de las copias), las envía una a una (retiradas primero, máximo 10 intentos por fila) con un Id determinista para que los reintentos no dupliquen, y mantiene en memoria la actividad y los perfiles consultados. `ISharingSignals` (`DeferredSharingSignals`) recibe los desbloqueos de `AchievementService` y el fin de sesión de `StudySessionService` sin bloquear el estudio. Las llamadas ligadas a una cuenta usan `IAuthenticatedApiCaller.CallAuthenticatedAsync(expectedAccountId, …)`, que no envía nada si la sesión vigente es de otra cuenta.
- `server/StudyFlow.Api/`: API ASP.NET Core con Identity y EF Core (SQL Server). Endpoints `/api/v1/auth/register`, `login`, `refresh`, `logout`, `/api/v1/me` (con `/me/posts`, `/me/showcase` y `/me/privacy`), `/api/v1/invitations`, `/api/v1/friend-requests`, `/api/v1/friends` (con `/friends/{id}/profile`), `/api/v1/blocks`, `/api/v1/reports`, `/api/v1/feed` y `/api/v1/posts/{id}/reaction`.
- `Services/`: `StudySessionService` conserva el cronómetro y la nota aunque se salga de la pantalla de sesión y los guarda en SQLite para recuperarlos si el sistema cierra la app; en modo Pomodoro deduce la fase del cronómetro y programa los avisos de fin de bloque; `PomodoroSettingsService` guarda el último modo y la duración de los bloques; `StudyStatsService` calcula los minutos de hoy, la racha, la semana y el progreso de las metas semanales (y valida que la meta esté entre 1 y 10 080 minutos); `StudyReminderService` valida y guarda los recordatorios, los convierte en un aviso por día y los programa antes de guardarlos; `INavigationService` centraliza la navegación de Shell.
- `Dialogs/`: `IDialogService`, el único punto que muestra alertas, confirmaciones y peticiones de texto.
- `Helpers/`: `ObservableObject`, `RelayCommand`, `AsyncRelayCommand` (captura errores y evita la doble pulsación), interfaz de recordatorios nativos, `Icons` (glifos de Material Symbols) los controles dibujados con `GraphicsView` (`ProgressBarView` y `ProgressRingView`), `IHapticService` (vibración con `HapticFeedback` en Android e iOS, vacía en Windows) y `FadeInBehavior` (aparición suave de las páginas).
  - Layouts adaptativos: `AdaptiveBreakpoints` (Compacto < 600, Medio, Expandido ≥ 1008), `AdaptiveColumns` (1 a 3
    columnas según un ancho mínimo), `SplitLayout` (contenido y panel lateral 3:2, apilados por debajo de 1008) y
    `ContentColumn` (680 para formularios y detalle; el estilo `WideScreenColumn` llega a 1200 en Expandido).
  - `AdaptiveStates.Groups`: en un `Style` compartido, los `AdaptiveTrigger` van en esta propiedad adjunta y no en
    `VisualStateManager.VisualStateGroups`, porque MAUI comparte los disparadores y solo responde el primer elemento.
    Las clases `ExpandedOnly` y `NarrowOnly` muestran u ocultan partes según el ancho.
  - `IKeyboardShortcutService`: atajos de Windows. Espacio pausa o reanuda en Sesión y Sala, Ctrl+N abre un objetivo
    nuevo en Hoy y Plan y F alterna el enfoque en una sesión iniciada. Esc sale del enfoque antes de volver atrás
    (`Services/BackShortcutHandler`). En Android e iOS no hace nada.
- `Platforms/Android/Helpers/` y `Platforms/iOS/Helpers/`: planificación y presentación de notificaciones mediante las APIs nativas de cada sistema; en Android, `FieldHandlers` quita el subrayado de Material a los campos.
- `Platforms/Windows/Helpers/`: `KeyboardShortcutService` (`KeyboardAccelerator` nativo de WinUI), anillo de foco de los botones, «Guardar como» nativo, ajustes de casillas y `ShellMenuHandlers` (filas del menú lateral sin el margen ni el indicador de WinUI, y sin su modo compacto propio: lo decide `AppShell` con `Window.SizeChanged`).
- `Resources/Styles/`: tokens de color con pares claro/oscuro (`Colors.xaml`, consumidos con `AppThemeBinding`) y estilos compartidos (`Styles.xaml`: tipografía, tarjetas, botones, campos y chips); los estilos de una sola pantalla viven en esa página.
- `Resources/Fonts/`: Open Sans y dos subconjuntos de Material Symbols Rounded (contorno y relleno) con solo los iconos que usa la app; para añadir uno hay que regenerarlos (ver `Helpers/Icons.cs`).

La base `studyflow.db3` vive en el directorio privado de datos de la app. La capa de datos crea y migra las tablas de forma perezosa y segura ante inicializaciones concurrentes; la versión del esquema se guarda en `PRAGMA user_version` y cada migración se ejecuta en una transacción sin perder datos. Las fechas de sesión se almacenan en UTC (con índice) y las estadísticas se agrupan según la fecha local del dispositivo (la racha mira hasta un año atrás y solo lee inicio y duración de cada sesión).

## Tests

```powershell
dotnet test tests/StudyFlow.Tests/StudyFlow.Tests.csproj
dotnet test tests/StudyFlow.Api.Tests/StudyFlow.Api.Tests.csproj
```

Pruebas xUnit de ViewModels, servicios, `Conexion` (con un `HttpMessageHandler` falso) y `DBManager` (con una base SQLite temporal), con dobles escritos a mano en `tests/StudyFlow.Tests/Fakes/`. La app incluye el destino `net10.0` para que el proyecto de tests pueda referenciarla.

`tests/StudyFlow.Api.Tests` prueba la API de extremo a extremo con `WebApplicationFactory`, SQLite en memoria y un reloj falso. No cubre las migraciones ni la concurrencia real de SQL Server.

## Decisiones y límites

- Se usa SQLite local para mantener disponible el flujo sin cuenta ni conexión.
- Iconos con fuentes TTF y gráficos (anillo, barras) con `GraphicsView` y layouts nativos: sin paquetes NuGet nuevos. La sombra solo se usa en elementos destacados, nunca en plantillas de listas.
- La pestaña activa no lleva la píldora de fondo de las maquetas: Shell no la permite sin un renderer propio.
- La UI sigue el tema del sistema y conserva el escalado de texto de MAUI. Las listas que crecen (plan e historial de sesiones) usan `CollectionView` virtualizado; el formulario y los títulos van en su cabecera.
- Una sesión iniciada sigue contando aunque se vuelva a Plan; para estudiar otro objetivo hay que finalizarla antes. El reloj de pantalla solo se refresca mientras la sesión está visible.
- Shell conserva una pila de navegación por pestaña, así que puede quedar una pantalla de sesión abierta en otra pestaña. `SessionViewModel` escucha `StudySessionService.StateChanged` y se mantiene al día. No se vacían las pestañas ocultas: en Windows, navegar en una pestaña oculta deja la navegación pendiente y cierra la app al volver a ella. La sesión sigue en curso y se retoma desde Hoy o desde Plan.
- Las metas semanales viven en la tabla `WeeklyGoal` (esquema v4): una fila global y como mucho una por tema, con la clave del tema. Cuentan las sesiones terminadas de lunes a domingo según la fecha local; la meta se cumple con los segundos reales, no con los minutos redondeados. Se editan con un diálogo de texto (vacío quita la meta). Progreso calcula la semana una sola vez por carga, así que el gráfico y las metas siempre muestran la misma aunque la carga cruce la medianoche del domingo, y el inicio de semana tiene en cuenta los cambios de hora. Los minutos por tema salen de una única consulta agrupada en SQLite.
- Tendencias (esquema v6): cada cambio de meta se anota en `WeeklyGoalHistory` con el lunes local de la semana (texto `yyyy-MM-dd`); una semana pasada usa la última fila de cada meta hasta esa semana, y `0` significa que se quitó. Las metas anteriores a la v6 cuentan desde la semana en que se actualizó la app. Cada semana se carga con una consulta por rango (índice de `StartedAtUtc`) que trae también la semana anterior día a día para compararla (la semana en curso se compara de lunes al mismo día de la anterior); el reparto por tema reutiliza la consulta agrupada y junta en «Otros (borrados)» las sesiones de objetivos o temas borrados. Los gráficos son nativos (`Border` y `ProgressBarView`), sin paquetes.
- Un objetivo pasa a «En progreso» al empezar su primera sesión; ese cambio se guarda junto a la sesión en curso. Los objetivos completados o archivados no admiten sesiones nuevas.
- La sesión en curso se guarda en SQLite (una fila en `ActiveStudySession`), no en `Preferences`: así vive junto al resto de datos y al finalizar pasa a `StudySessions` en la misma transacción. Se guarda la hora de inicio o reanudación (UTC) y el tiempo acumulado, no un contador; por eso solo se escribe al iniciar, pausar o reanudar y la nota se guarda 1 s después de dejar de escribir. Si la app se cerró con el cronómetro en marcha, al volver incluye el tiempo transcurrido; si estaba en pausa, sigue en pausa.
- Pomodoro: la fase se calcula a partir del tiempo de cronómetro (estudio y descanso se alternan sin parar y las pausas detienen las dos), así que se recupera igual que el cronómetro; la sesión en curso guarda el modo y los bloques con los que empezó (esquema v5). Los avisos se programan por adelantado (unas 4 horas, como mucho 16) al empezar, reanudar, restaurar y pasar a segundo plano, y se cancelan al pausar o finalizar. Android usa alarmas exactas si el permiso `SCHEDULE_EXACT_ALARM` está concedido (en Android 14+ se concede en Ajustes, desde la pista de Sesión) y, si no, alarmas que pueden retrasarse unos minutos; iOS usa `UNTimeIntervalNotificationTrigger` y no muestra el aviso con la app en primer plano (ahí avisa la vibración). Tras reiniciar el dispositivo, los avisos vuelven al abrir la app. En Windows no hay avisos del sistema. Hoy muestra el tiempo total de la sesión, pero sus minutos solo cuentan los bloques de estudio.
- Recordatorios (esquema v7):
  - Se guardan en la tabla `StudyReminder`. El recordatorio diario antiguo de `IPreferences` se migra solo, una vez.
  - El máximo es 6: 6 × 7 = 42 avisos, más los 16 del Pomodoro, quedan por debajo del límite de 64 avisos pendientes de iOS.
  - Android programa una alarma puntual por recordatorio y día. Es exacta si el permiso `SCHEDULE_EXACT_ALARM` está concedido; si no, puede retrasarse unos minutos. Al sonar, programa la de la semana siguiente a la misma hora local.
  - Android vuelve a registrar las alarmas al reiniciar el dispositivo, al cambiar la hora o la zona horaria, al conceder las alarmas exactas y al abrir la app.
  - iOS usa un `UNCalendarNotificationTrigger` semanal por día.
  - En Windows se puede gestionar la lista, pero no llegan avisos.
- No hay sincronización en la nube: el historial de estudio no sale del dispositivo.
- Cuentas opcionales (etapa 2 del roadmap social, tramo A):
  - Correo y contraseña con ASP.NET Core Identity. La API emite un JWT de acceso de 15 minutos y un token de refresco rotatorio por dispositivo (60 días, 180 como máximo por familia) del que solo guarda el hash. Reutilizar un token ya rotado revoca toda su familia.
  - La sesión se guarda en `SecureStorage`, fuera de SQLite, así que no viaja en las copias de seguridad de la app; en Android ese archivo se excluye además de la copia automática del sistema (si cambia el `ApplicationId` hay que actualizar los dos XML de `Platforms/Android/Resources/xml/`). En `Preferences` solo queda el identificador de la última cuenta vinculada.
  - El historial es del dispositivo, no de la cuenta: cerrar sesión o cambiar de cuenta no lo borra ni lo sube. Entrar con una cuenta distinta de la última vinculada, o crear otra, pide confirmación antes de guardar nada. Solo se envían el correo, la contraseña y el nombre visible que se escribe en el formulario; crear la cuenta no cambia el alias local.
  - Cerrar sesión siempre funciona en local; la revocación en el servidor se intenta en segundo plano. Solo un rechazo explícito del servidor (`invalid_refresh_token`) cierra la sesión: un error de red, un 403 o un 5xx la conservan.
  - Solo «Amigos» hace llamadas de red al abrirse; Perfil lee el estado de la cuenta del dispositivo.
  - Destino previsto: Azure App Service con Azure SQL. Aún no hay despliegue: Release no tiene servidor salvo que se compile con `-p:ApiBaseUrl=...`. Con el emulador de Android no se puede usar la API local (`localhost` es el propio emulador).
  - Amigos (tramo B): canjear un código crea una solicitud que la otra persona debe aceptar. Hay un único código activo por cuenta y el servidor guarda solo su hash, así que el código solo se ve al crearlo (tras reiniciar la app hay que crear otro para verlo). La lista de amigos y solicitudes se guarda solo en memoria: no entra en SQLite ni en las copias y se borra al cerrar sesión o cambiar de cuenta; sin conexión se muestra la última copia de esa ejecución, si la hay. Sin probar a mano ni contra SQL Server.
  - Bloqueo, reporte, privacidad y eliminación (tramo C): desde «Amigos», el botón «Más…» de cada amigo o solicitud permite bloquear (borra la amistad y las solicitudes de la pareja e impide nuevas en ambos sentidos; la otra persona no recibe aviso, pero al canjear el código ve «No puedes enviar una solicitud a esta persona») y reportar (motivo de una lista y comentario opcional, obligatorio con «Otro»; después ofrece bloquear). «Cuenta» → «Privacidad» reúne el interruptor «Aceptar solicitudes nuevas», la lista de bloqueados con «Desbloquear» (no restaura la amistad), qué datos guarda el servidor y la eliminación de la cuenta: pide la contraseña y es inmediata e irreversible; borra en el servidor la cuenta y sus datos sociales, conserva los reportes desvinculados y, en el dispositivo, cierra la sesión y olvida la cuenta vinculada sin tocar el historial. Los reportes se guardan en la tabla `Reports` y se atienden a mano. Probado a mano en Windows contra SQL Server LocalDB; sin probar en Android ni iOS.
  - Recuperación de acceso y confirmación de correo (tramo D):
    - **Recuperar la contraseña:** en «Cuenta», «¿Has olvidado la contraseña?» envía por correo un código de 6 números que caduca en 15 minutos. Se escribe en la app junto con la contraseña nueva.
    - **Al cambiarla:** se cierran las sesiones de todos los dispositivos, también los tokens de acceso vigentes, y se vuelve a entrar con la contraseña nueva.
    - **Confirmar el correo:** es opcional. El alta envía un código y «Cuenta» muestra una tarjeta para confirmarlo.
    - **Límites:** 5 intentos por código, 60 s entre envíos y, en cada hora, como mucho 5 envíos y 10 fallos por cuenta.
    - **Correo:** el servidor envía por SMTP con MailKit. Sin `Email:Smtp:Host`, en Development el correo se escribe en el log (así se ve el código en local).
    - Sin probar a mano ni con un servidor SMTP real.
- Compartir logros y reacciones (etapa 3 del roadmap social):
  - Privado por defecto. El compartir automático solo actúa al desbloquear o cumplir, nunca hacia atrás. De la meta semanal solo se publican la semana y los minutos de la meta global; nunca temas, objetivos ni notas.
  - El servidor solo muestra publicaciones propias o de amistades actuales sin bloqueo; un recurso ajeno responde como inexistente. Eliminar una amistad o bloquear borra las reacciones cruzadas; borrar la cuenta borra publicaciones, vitrina y reacciones.
  - Las reacciones solo muestran recuentos y la reacción propia, no quién reaccionó. La vitrina publicada es la local, limitada a los logros compartidos.
  - Probado a mano en Windows contra SQL Server LocalDB, salvo la meta semanal automática y el uso sin conexión; sin probar en Android ni iOS.
- Retos cooperativos (etapa 4 del roadmap social):
  - «Perfil» → «Retos» (solo con cuenta). Un reto dura una semana desde la fecha elegida, en la zona horaria del organizador; cada participante (máximo 6) fija su meta de minutos antes del inicio y el grupo lo consigue si todos los activos la cumplen. Sin clasificaciones por minutos.
  - Las bajas tras el inicio se excluyen del resultado; quien sale antes del inicio deja de ver el reto. Si el organizador sale antes del inicio, el reto se cancela; después, sigue.
  - Solo cuenta la parte de cada sesión dentro del periodo. Hay 48 h tras el fin para enviar sesiones hechas sin conexión; hasta entonces el resultado es provisional, y después se consolida.
  - Con el grupo solo se comparten el nombre visible, la meta, los minutos contados y si se ha cumplido. La app envía por dispositivo el conjunto de sesiones del periodo (Id, inicio y duración) al abrir la app, al volver a primer plano, al terminar una sesión y al abrir «Retos»; el servidor deduplica por sesión. El identificador del dispositivo queda fuera de las copias del sistema (`IDeviceIdStore`). Sin migración de SQLite.
  - Tests automáticos; sin probar a mano, sin desplegar y sin compilar en iOS.
- Salas de estudio con Pomodoro compartido (etapa 5 del roadmap social):
  - **Acceso y límites:** «Perfil» → «Salas», solo con cuenta. El organizador crea la sala con un plan fijo: estudio de 5 a 90 min, descanso de 1 a 30 min y de 1 a 8 bloques, 4 h como máximo. Comparte un código de 8 caracteres que caduca a las 24 h. Pueden entrar de 2 a 6 amigos del organizador, y cada cuenta solo puede tener una sala abierta.
  - **Control:** solo el organizador inicia, pausa, termina y expulsa. Si sale, la sala termina para todos.
  - **Sincronización:** sin paquetes nuevos. Con la pantalla visible, la app consulta el estado cada 5 s. La fase se calcula a partir del plan y de los tramos en marcha que guarda el servidor, corrigiendo el desfase de reloj.
  - **Presencia:** cada participante aparece como estudiando, descansando, en espera o desconectado; sin un latido en 30 s, desconectado.
  - **Registro personal:** el tiempo de estudio se guarda solo en el dispositivo, como una sesión del objetivo elegido al entrar. Los descansos no cuentan y se sigue contando sin conexión. Con la sala no se comparten ni el objetivo, ni las notas, ni los minutos.
  - **Una sesión cada vez:** no se puede entrar con una sesión local iniciada, ni iniciar una sesión local estando en una sala. Tampoco se puede restaurar una copia con una sala activa.
  - **Datos locales:** SQLite v10 añade `ActiveRoomSession`, que queda fuera de las copias.
  - **Salir sin conexión:** «Salir igualmente» cierra el estudio en el dispositivo y deja la salida pendiente hasta tener red.
  - Tests automáticos; sin probar a mano, sin desplegar y sin compilar en iOS.
- Logros y perfil (esquema v8; el v9 solo añade la cola social): solo cuentan sesiones finalizadas con al menos un segundo real de estudio, excluyendo descansos Pomodoro e inicios futuros. Finalizar inmediatamente conserva una sesión de cero segundos en el historial y la exportación, pero no cuenta como sesión ni día activo en las estadísticas (racha, sesiones de la semana, actividad diaria, primera semana navegable de Progreso). La fecha local del inicio determina el día y la semana (lunes a domingo); las metas históricas usan la evidencia conservada para esa semana. Los desbloqueos permanecen aunque se borren sesiones, mientras que el progreso bloqueado puede bajar. La fecha histórica se presenta como reconocimiento, sin inventar cuándo se obtuvo.
- La evaluación de logros usa revisiones persistentes y caché; se ejecuta al finalizar, cambiar metas y cargar Hoy/Tú, nunca por tic. Un fallo posterior al guardado de sesión deja la evaluación pendiente para reintentar. Las celebraciones se reclaman atómicamente antes de mostrarlas: como máximo una vez. Un lote reclamado y no presentado (p. ej. al salir de Sesión durante la reclamación) espera en `CelebrationInbox`, un buzón Singleton en memoria que descarta lotes de otra generación tras restaurar; si el proceso termina con un lote sin recoger, el banner no se ve, pero el logro permanece en el perfil.
- Las copias incluyen alias, vitrina, desbloqueos y celebraciones consumidas. Restaurar sustituye el estado; no mezcla logros con los del dispositivo. Las copias anteriores a v8 incorporan el historial sin avisos masivos. Al restaurar, el alias se recorta a 30 elementos de texto Unicode y se descartan destacados desconocidos, bloqueados o fuera de las posiciones 0–2; se compacta el orden restante. Los CSV siguen siendo de sesiones y objetivos.
- Las capturas son de Windows y del emulador de Android; no hay capturas de iOS (necesita un Mac).

## Mejoras futuras

- Añadir capturas de iOS y una guía visual de instalación.
- Exportación y copia de seguridad local.
- Fechas límite con el ritmo diario recomendado.
- Sincronización opcional con la API, solo cuando se necesite acceso desde varios dispositivos.
