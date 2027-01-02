<p align="center">
  <img src=".github/images/portada.png" alt="StudyFlow en Windows y Android: resumen del día, sesión Pomodoro y progreso semanal" width="100%">
</p>

<h1 align="center">StudyFlow</h1>

<p align="center">
  App nativa para organizar objetivos de estudio, cronometrar sesiones y ver tu progreso.<br>
  Funciona sin conexión y sin cuenta. Si quieres, también en compañía.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/.NET%20MAUI-C%23%20%2B%20XAML-244B3D" alt=".NET MAUI, C# y XAML">
  <img src="https://img.shields.io/badge/plataformas-Android%20%C2%B7%20Windows%20%C2%B7%20iOS-E8912D" alt="Android, Windows e iOS">
  <img src="https://img.shields.io/badge/API-ASP.NET%20Core%20%2B%20SQL%20Server-512BD4" alt="API ASP.NET Core y SQL Server">
</p>

<p align="center">
  <a href="#funciones">Funciones</a> ·
  <a href="#capturas">Capturas</a> ·
  <a href="#puesta-en-marcha">Puesta en marcha</a> ·
  <a href="#arquitectura">Arquitectura</a> ·
  <a href="#estado-del-proyecto">Estado</a>
</p>

## Funciones

**Planificar**
- Temas y objetivos con duración estimada, prioridad y estado.
- Meta semanal de minutos, global y por tema.
- En Windows, calendario del mes (o de la semana) en Hoy: planifica bloques con objetivo y minutos, mira lo estudiado cada día y empieza por el siguiente paso.
- Hasta 6 recordatorios con hora y días de la semana (avisos nativos en Android e iOS).

**Estudiar**
- Cronómetro libre, con o sin duración, o Pomodoro con bloques configurables.
- Sonido al cumplirse el tiempo, con cuatro tonos y volumen propio.
- Descansos: en Pomodoro van en los bloques y, en modo libre sin límite, la app los propone a los 40 minutos seguidos.
- Tareas por sesión: apunta los temas que quieres ver y márcalos; lo que no termines queda para la próxima.
- Modo enfoque: solo el reloj, sin distracciones.
- La sesión en curso se recupera aunque el sistema cierre la app.
- Notas por sesión, historial por objetivo y resumen al terminar.
- Si se te olvida parar el cronómetro, la app te pregunta y puedes ajustar el tiempo. También se corrigen o borran sesiones del historial.

**Ambiente de estudio** (en Windows)
- Hoguera animada: el fuego se simula mientras se ve, sin vídeo ni bucles. También hay una vista con la pantalla en negro.
- Sonido de fondo: lluvia y naturaleza generadas por la propia app, o un archivo de audio tuyo.
- Control de la música que ya suena en el equipo (Spotify, YouTube en el navegador u otra app): qué suena, pausar o reanudar y siguiente, sin conectar ninguna cuenta.

**Ver el progreso**
- Minutos por día, comparación con la semana anterior y reparto por tema.
- Mapa de constancia de las últimas 53 semanas, racha de días y 22 logros en tres niveles, con lo que falta para los más cercanos.
- Logros propios con tu nombre, tu icono y tu cifra: horas, sesiones, días o racha, de un tema o de todos. No se comparten.

**Estudiar en compañía** (opcional, con cuenta)
- Amigos por código de invitación, actividad con reacciones y retos cooperativos.
- Salas de estudio con un Pomodoro compartido para 2 a 6 personas.
- Privado por defecto: el historial, los objetivos y las notas no salen del dispositivo.

**Y además:** tema claro y oscuro, español e inglés, diseño adaptable, atajos de teclado en Windows, exportación a CSV y
copia de seguridad local.

## Capturas

Capturas reales de la app con datos de ejemplo.

### Android

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/images/android-oscuro.png">
  <img src=".github/images/android-claro.png" alt="Android: Hoy, Plan, Sesión y Progreso" width="100%">
</picture>

<details>
<summary>Ver en los dos temas</summary>

![Android en tema claro](.github/images/android-claro.png)
![Android en tema oscuro](.github/images/android-oscuro.png)

</details>

### Windows

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/images/windows-progreso-oscuro.png">
  <img src=".github/images/windows-progreso-claro.png" alt="Progreso en Windows: semana, metas, reparto por tema y mapa de constancia" width="100%">
</picture>

| Plan con el detalle del objetivo | Hoy con el calendario del mes |
| :---: | :---: |
| ![Plan en Windows](.github/images/windows-plan.png) | ![Hoy en Windows con el calendario del mes, tema oscuro](.github/images/windows-hoy-oscuro.png) |
| **Sesión Pomodoro** | **Modo enfoque** |
| ![Sesión en Windows, tema oscuro](.github/images/windows-sesion-oscuro.png) | ![Modo enfoque en Windows](.github/images/windows-enfoque.png) |
| **Sala de estudio compartida** | **Actividad de los amigos** |
| ![Sala de estudio en Windows](.github/images/windows-sala.png) | ![Actividad en Windows](.github/images/windows-actividad.png) |

<details>
<summary>Resumen al terminar una sesión</summary>

![Resumen de la sesión en Windows](.github/images/windows-resumen.png)

</details>

## Tecnología

| Parte | Tecnología |
| --- | --- |
| App | .NET 10, .NET MAUI, C# y XAML con bindings compilados, MVVM sin librerías externas |
| Datos locales | SQLite (`sqlite-net-pcl`) con esquema versionado y migraciones |
| API (opcional) | ASP.NET Core Minimal APIs, Identity, EF Core y SQL Server; JWT con token de refresco rotatorio |
| Infraestructura | Bicep para Azure: App Service, Azure SQL y Key Vault, con identidad administrada y sin contraseñas |
| Tests | xUnit: más de 1000 entre la app y la API |

## Puesta en marcha

**Requisitos:** .NET SDK 10 y el workload de .NET MAUI (o Visual Studio con ese workload). iOS necesita además un Mac con Xcode.

```powershell
dotnet workload restore
dotnet restore StudyFlow.slnx
```

**Windows**

```powershell
dotnet build StudyFlow.csproj -f net10.0-windows10.0.19041.0 -t:Run
```

**Android** (con un emulador abierto o un móvil conectado)

```powershell
dotnet build StudyFlow.csproj -f net10.0-android -t:Run
```

También puedes abrir `StudyFlow.slnx` en Visual Studio y elegir el destino.

### API en local (opcional)

Solo la necesitan las funciones con cuenta: amigos, actividad, retos y salas. No hace falta Azure, solo SQL Server LocalDB
(se instala con Visual Studio en Windows).

```powershell
dotnet dev-certs https --trust
sqllocaldb start MSSQLLocalDB
dotnet run --project server/StudyFlow.Api/StudyFlow.Api.csproj --launch-profile https
```

- Escucha en `https://localhost:7180`, la dirección que usa la app compilada en **Debug**. Crea la base `StudyFlowDev` y aplica
  las migraciones al arrancar. `https://localhost:7180/health` responde `Healthy`.
- Después, ejecuta la app en Windows y crea una cuenta en **Tú** → **Cuenta**. Sin SMTP configurado, los códigos por correo
  se escriben en el registro de la API.
- La clave JWT de `appsettings.Development.json` es pública y **solo de desarrollo**: la API no arranca con ella fuera de `Development`.
- En macOS o Linux, usa SQL Server en Docker y cambia `ConnectionStrings__Default`.
- Desde un emulador o un móvil, `localhost` no es tu PC: prueba las funciones con cuenta en Windows o contra una API desplegada.

<details>
<summary>Elegir el servidor al compilar</summary>

La dirección sale de la propiedad MSBuild `ApiBaseUrl` y solo admite HTTPS. Sin valor, Debug usa la API local y Release no tiene
servidor, así que las funciones con cuenta avisan de que no están disponibles.

```powershell
dotnet build StudyFlow.csproj -f net10.0-android -c Release -p:ApiBaseUrl=https://mi-api.azurewebsites.net/
```

</details>

Más información: [API](server/StudyFlow.Api/README.md) · [despliegue en Azure](infra/README.md).

### Tests

```powershell
dotnet test tests/StudyFlow.Tests/StudyFlow.Tests.csproj
dotnet test tests/StudyFlow.Api.Tests/StudyFlow.Api.Tests.csproj
```

Los de la app cubren ViewModels, servicios y `DBManager` con una base temporal. Los de la API la prueban de extremo a extremo con
`WebApplicationFactory` y SQLite en memoria; los que usan SQL Server se activan con `STUDYFLOW_SQLSERVER_TESTS=1`.

## Arquitectura

```text
Views (XAML) ──> ViewModel ──┬──> DBManager ──────────> SQLite local
                             ├──> Services ───────────> cronómetro, estadísticas, logros, recordatorios
                             ├──> Dialogs / navegación
                             └──> Services ──> Conexion ──> API ASP.NET Core ──> SQL Server   (opcional)
```

- **Local primero.** SQLite es la fuente de datos; la app no espera a la red para estudiar.
- **Una página, un ViewModel**, con inyección de dependencias por constructor y sin lógica en el code-behind.
- **Un solo punto de acceso** a cada recurso: `DBManager` para SQLite y `Conexion` para la API.
- **Código nativo aislado** en `Platforms/<OS>/Helpers`: alarmas, notificaciones, sonido, controles multimedia, atajos y menú lateral.

```text
Views/ · ViewModel/ · Models/     interfaz y estado
Data/ · Services/ · Dialogs/      datos, lógica y diálogos
Helpers/ · Platforms/             controles propios y código nativo
server/StudyFlow.Api/             API de cuentas y funciones sociales
infra/                            infraestructura de Azure en Bicep
tests/                            tests de la app y de la API
```

El detalle de cada parte y el porqué de las decisiones están en [ARCHITECTURE.md](ARCHITECTURE.md).

## Estado del proyecto

Versión actual: **1.2.1**.

| Parte | Estado |
| --- | --- |
| Android y Windows | Funcionan; son las plataformas de las capturas |
| iOS | Con código propio, pero sin probar: falta un Mac |
| Funciones con cuenta | Funcionan con la API en local; no hay un servidor público |

**Próximos pasos**
- Integración y despliegue continuos con GitHub Actions.
- Sincronización opcional entre dispositivos.
- Fechas límite con el ritmo diario recomendado.

## Créditos

Fuentes [Open Sans](https://fonts.google.com/specimen/Open+Sans) y
[Material Symbols](https://fonts.google.com/icons), de Google, con licencia
[Apache 2.0](licenses/Apache-2.0.txt). Más detalles en [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

© 2026 Daniel Diaz. Todos los derechos reservados.
