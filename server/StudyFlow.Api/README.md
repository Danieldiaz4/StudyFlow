# StudyFlow.Api

API ASP.NET Core (.NET 10, Minimal APIs) para las cuentas opcionales de StudyFlow
(roadmap social, etapa 2): alta, acceso, renovación y cierre de sesión (tramo A), invitaciones por
código y amistades (tramo B), y bloqueo, reportes, privacidad y eliminación de cuenta (tramo C);
logros compartidos y reacciones (etapa 3), retos cooperativos (etapa 4), y la recuperación de la contraseña y la
confirmación opcional del correo con códigos de 6 dígitos (cierre de la etapa 2).
La app sigue funcionando sin esta API.

## Arrancar en local

Requisitos: SDK de .NET con el runtime de ASP.NET Core 10 y SQL Server LocalDB (`MSSQLLocalDB`).

```powershell
sqllocaldb start MSSQLLocalDB
cd server/StudyFlow.Api
dotnet run --launch-profile https   # https://localhost:7180 y http://localhost:5180
```

En `Development` se usa `appsettings.Development.json`: base de datos `StudyFlowDev` en LocalDB,
migraciones aplicadas al arrancar y una clave JWT **solo de desarrollo**. Ese archivo está en el
repositorio, así que **no se publica** (`CopyToPublishDirectory="Never"` en el `.csproj`) y su clave
(prefijo `SOLO-DESARROLLO`) se rechaza al arrancar en cualquier entorno distinto de `Development`.
Comprobación rápida: `GET http://localhost:5180/health` → `200 Healthy`.

Migraciones (herramienta local `dotnet-ef`, manifiesto en `.config/dotnet-tools.json`):

```powershell
cd server/StudyFlow.Api
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet tool run dotnet-ef migrations add <Nombre> --output-dir Migrations
```

## Endpoints (`/api/v1`, JSON camelCase)

| Método | Ruta | Respuesta |
|---|---|---|
| POST | `/auth/register` | 201 `AuthResponse` · 409 `email_taken` · 400 `validation_failed` |
| POST | `/auth/login` | 200 `AuthResponse` · 401 `invalid_credentials` / `locked_out` |
| POST | `/auth/refresh` | 200 `AuthResponse` (token de refresco nuevo) · 401 `invalid_refresh_token` |
| POST | `/auth/logout` | 204 (idempotente) |
| POST | `/auth/password-reset` | Cuerpo `{ email }` → 202 sin cuerpo, exista o no la cuenta · 400 `validation_failed` · 429 |
| POST | `/auth/password-reset/confirm` | Cuerpo `{ email, code, newPassword }` → 204 · 400 `validation_failed` (`email`, `code`, `newPassword`) / `invalid_code` · 429 |
| GET/PUT | `/me` (Bearer) | 200 `{ accountId, email, displayName, emailConfirmed }` · 401 `unauthorized` |
| POST | `/me/email-confirmation` (Bearer) | 202 sin cuerpo · 409 `email_already_confirmed` · 429 |
| POST | `/me/email-confirmation/confirm` (Bearer) | Cuerpo `{ code }` → 200 `MeResponse` (idempotente si ya estaba confirmado) · 400 `validation_failed` / `invalid_code` · 429 |
| GET | `/me/privacy` (Bearer) | 200 `{ acceptsFriendRequests, autoShareAchievements, autoShareWeeklyGoals }` |
| PUT | `/me/privacy` (Bearer) | Cuerpo `{ acceptsFriendRequests, autoShareAchievements?, autoShareWeeklyGoals? }` → 200 como el GET · 400 si falta `acceptsFriendRequests` |
| POST | `/me/delete` (Bearer) | Cuerpo `{ password }` → 204 · 400 `validation_failed` / `invalid_password` · 423 `locked_out` · 429 |
| POST | `/invitations` (Bearer) | 200 `{ code, expiresAtUtc }` (revoca el código anterior) · 429 |
| GET | `/invitations/current` (Bearer) | 200 `{ active, expiresAtUtc }` |
| DELETE | `/invitations/current` (Bearer) | 204 (idempotente) |
| POST | `/friend-requests` (Bearer) | 201 `FriendRequestItem` · 400 · 404 `invitation_invalid` · 409 `own_invitation` / `account_blocked` / `blocked_by_account` / `request_already_pending` / `already_friends` / `requests_closed` / `friend_limit_reached` / `request_limit_reached` · 429 |
| GET | `/friend-requests` (Bearer) | 200 `{ incoming, outgoing }` (más recientes primero) |
| POST | `/friend-requests/{id}/accept` (Bearer) | 200 `FriendItem` · 404 `request_not_found` · 409 `friend_limit_reached` |
| POST | `/friend-requests/{id}/reject` (Bearer) | 204 · 404 `request_not_found` |
| DELETE | `/friend-requests/{id}` (Bearer, cancelar) | 204 · 404 `request_not_found` |
| GET | `/friends` (Bearer) | 200 `{ friends: [{ accountId, displayName, sinceUtc }] }` ordenado por nombre |
| DELETE | `/friends/{accountId}` (Bearer) | 204 (idempotente) |
| GET | `/blocks` (Bearer) | 200 `{ blocked: [{ accountId, displayName, blockedAtUtc }] }` (más recientes primero) |
| PUT | `/blocks/{accountId}` (Bearer) | 200 `{ accountId, displayName, blockedAtUtc }` (idempotente) · 404 `account_not_found` · 409 `block_limit_reached` |
| DELETE | `/blocks/{accountId}` (Bearer) | 204 (idempotente) |
| POST | `/reports` (Bearer) | Cuerpo `{ accountId, reason, comment? }` → 204 · 400 `validation_failed` · 404 `account_not_found` · 429 |
| GET | `/health` (sin prefijo) | 200 |

Los errores son `application/problem+json` con la extensión `code`. `/auth/*` tiene límite de
peticiones por IP del cliente (`429` con `code = rate_limited` y `Retry-After`), con dos cubos
independientes: `login`/`register` (`RateLimiting:Auth`) y `refresh`/`logout` (`RateLimiting:Session`).
Así una ráfaga de intentos de acceso desde una red con NAT no impide renovar ni cerrar sesión.
Las IPv6 se agrupan por prefijo /64.

### Invitaciones y amistades

- Cada cuenta tiene como mucho un código activo (la clave de `Invitations` es la cuenta): 8 caracteres sin
  ambiguos (sin 0/O/1/I/L), generado con `RandomNumberGenerator`, válido `Friends:InvitationLifetimeDays`
  días y reutilizable. Solo se guarda su SHA-256; el código en claro se devuelve únicamente al crearlo. Al
  canjearlo se ignoran mayúsculas, espacios y guiones.
- Canjear crea una solicitud pendiente; el dueño del código la acepta o rechaza y el emisor puede cancelarla.
  Rechazar o cancelar borra la solicitud (se puede volver a pedir). Aceptar crea la amistad y borra la
  solicitud en una transacción.
- La base impide los duplicados aunque haya peticiones simultáneas: índice único por pareja ordenada en
  `FriendRequests` (una pendiente por pareja, en cualquier sentido) y clave por pareja en `Friendships`. Las
  violaciones de unicidad se responden con el 409 correspondiente.
- Nunca se expone el email de otra cuenta. Un recurso ajeno responde igual que uno inexistente (404).
- Las FK dobles a `AspNetUsers` no tienen cascada (SQL Server no lo permite): antes de borrar una cuenta hay
  que llamar a `IFriendsService.DeleteSocialDataAsync`.
- `POST /invitations` y `POST /friend-requests` tienen límite por cuenta (claim `sub`), con cubos propios.
  `POST /friend-requests` tiene además un cubo por IP encadenado (`RateLimiting:FriendRequestsByIp`): la
  petición debe pasar los dos, así que crear cuentas nuevas no permite eludir el límite de canjes. El resto
  de endpoints sociales (`GET /friends`, `DELETE /friends/{id}`, `GET /friend-requests`, `accept`, `reject`,
  `DELETE /friend-requests/{id}` y `GET`/`DELETE /invitations/current`) comparten un cubo holgado por cuenta
  (`RateLimiting:Social`). Los límites sociales se aplican tras la autorización: sin token válido se
  responde 401 sin gastar cupo.
- Al pedir amistad se comprueba primero la solicitud pendiente y después la amistad, y el insert vuelve a
  comprobar la amistad dentro de su transacción: no puede quedar una solicitud entre dos amigos. Eliminar una
  amistad borra también cualquier solicitud pendiente de esa pareja en la misma transacción.
- Los límites `Friends:MaxFriends` y `Friends:MaxPendingOutgoingRequests` son orientativos: N peticiones
  simultáneas pueden dejar el total hasta N − 1 por encima.

### Bloqueo, reportes, privacidad y eliminación de cuenta (tramo C)

- **Bloquear** (`PUT /blocks/{accountId}`) solo es posible si hay relación actual: amistad o solicitud
  pendiente en cualquier sentido. Si no la hay, la cuenta no existe o es la propia: 404 `account_not_found`
  (indistinguibles). En una transacción se guarda el bloqueo y se borran la amistad y las solicitudes de la
  pareja; si esos borrados no encuentran nada (la relación desapareció a la vez), no se confirma. Máximo
  `Friends:MaxBlocks` bloqueos por cuenta (orientativo). Desbloquear no restaura la amistad.
- Con un bloqueo en cualquier sentido no se pueden crear solicitudes: el que canjea recibe 409
  `account_blocked` si bloqueó él al dueño del código (tiene prioridad) o `blocked_by_account` si el dueño le
  bloqueó. El insert de la solicitud vuelve a comprobar el bloqueo en su transacción, aceptar también (si hay
  bloqueo, la solicitud se borra y responde 404 `request_not_found`), y `GET /friend-requests` no muestra
  solicitudes de parejas con bloqueo.
- **Privacidad**: con `acceptsFriendRequests = false` el código de la cuenta sigue existiendo pero canjearlo
  da 409 `requests_closed` (después de las comprobaciones de bloqueo, solicitud pendiente y amistad).
- **Reportar** (`POST /reports`) exige relación actual o que quien reporta tenga bloqueada a la cuenta; si no,
  404 `account_not_found`. `reason`: `spam`, `harassment`, `inappropriate_name`, `impersonation` u `other`
  (este exige `comment`). `comment` ≤ 500 caracteres. Un reporte abierto repetido del mismo emisor sobre la
  misma cuenta responde 204 sin duplicarse (índice único filtrado). Se guarda una instantánea del nombre
  visible del reportado. Se atienden a mano.
- **Eliminar la cuenta** (`POST /me/delete`) pide la contraseña. Una contraseña errónea responde 400
  `invalid_password` y cuenta como intento fallido (el mismo contador que `login`); con la cuenta bloqueada por
  intentos responde **423** `locked_out` (no 401 como en `login`: con un token válido, un 401 haría que la app
  cerrara la sesión). Si es correcta, en una transacción se borran bloqueos, solicitudes, amistades, invitación,
  sesiones de refresco y la cuenta, y los reportes hechos o recibidos se anonimizan (FK a `NULL`). Es
  irreversible. El servidor nunca guarda el historial de estudio.
- Cada petición autenticada comprueba que la cuenta del token existe (una lectura por clave primaria al
  validar el JWT): tras eliminar una cuenta, sus tokens de acceso aún vigentes reciben 401 `unauthorized` en
  cualquier endpoint, sin gastar cupo. La misma lectura compara el claim privado `sst` del token (SHA-256 del
  `SecurityStamp`, truncado a 16 bytes en base64url, en tiempo constante) con el sello vigente: si falta o no
  coincide, 401. Cambiar el sello (al restablecer la contraseña o, a mano, en el bloqueo de una cuenta reportada que hace el
  operador) corta al momento los tokens de
  acceso ya emitidos. Editar el perfil, la privacidad o confirmar el correo no lo cambian.
- Límites por cuenta: `GET`/`PUT /me/privacy` y `/blocks` usan el cubo común `RateLimiting:Social`;
  `POST /me/delete` tiene `RateLimiting:AccountDeletion` (5 por minuto) y `POST /reports`
  `RateLimiting:Reports` (10 por hora).

### Logros compartidos, actividad y reacciones (etapa 3)

Todas las rutas requieren token y usan el
cubo `RateLimiting:Social`. Un recurso ajeno o no visible responde igual que uno inexistente: 404 `not_found`.

| Método | Ruta | Respuesta |
| --- | --- | --- |
| POST | `/me/posts` | Cuerpo `{ id, kind: "achievement"\|"weekly_goal", achievementId?, weekStart?, goalMinutes?, occurredAtUtc }` → 201 `PostDto` · 200 con la existente (mismo `id` o mismo logro/semana del autor) · 409 `conflict` (`id` de otra cuenta) · 409 `post_limit` · 400 `invalid_achievement` / `validation_failed` |
| GET | `/me/posts?kind=` | 200 `{ items }`: todos los logros y las 20 metas más recientes (`kind` opcional filtra) |
| DELETE | `/me/posts/{id}` | 204 siempre; borra sus reacciones y su logro de la vitrina |
| PUT | `/me/showcase` | Cuerpo `{ achievementIds }` (≤ 3, sin repetidos; vacío la quita) → 200 mismo cuerpo · 400 `not_shared` / `invalid_achievement` / `validation_failed` |
| GET | `/friends/{accountId}/profile` | 200 `{ accountId, displayName, showcase, achievements }` · 404 sin amistad actual o con bloqueo |
| GET | `/feed?before=&limit=` | 200 `{ items: FeedItemDto[], nextCursor }` (propias y de amistades, `(createdAtUtc, id)` descendente; `limit` 1–50, 20 por defecto) · 400 `invalid_cursor` / `validation_failed` |
| PUT | `/posts/{id}/reaction` | Cuerpo `{ type: "applause"\|"cheer"\|"fire"\|"party" }` → 200 `{ applause, cheer, fire, party, mine }` · 400 `invalid_reaction` / `own_post` · 404 |
| DELETE | `/posts/{id}/reaction` | 200 resumen (idempotente) · 404 |

- `occurredAtUtc` entre 2026-01-01 y 5 minutos en el futuro. `weekStart` en `yyyy-MM-dd`, lunes, desde
  2025-12-29 hasta mañana (UTC). `goalMinutes` 1–10 080. Los campos del otro tipo deben ir ausentes o nulos.
- Los duplicados los impiden índices únicos (Id, logro por autor, semana por autor, reacción por persona); ante
  una violación por peticiones simultáneas se relee y se responde como si ya existiera.
- **Eliminar una amistad o bloquear** borra en la misma transacción las reacciones de cada uno sobre las
  publicaciones del otro. **Eliminar la cuenta** borra sus publicaciones, su vitrina y sus reacciones.
- `GET`/`PUT /me/privacy` añaden `autoShareAchievements` y `autoShareWeeklyGoals` (apagados por defecto; en el
  `PUT` son opcionales y `null` no cambia nada). El servidor solo guarda la preferencia; publica la app.
- El catálogo de logros válidos está en `Services/AchievementIds.cs` y debe coincidir con el de la app.

### Retos cooperativos (etapa 4)

Todas las rutas requieren token. Crear e invitar
usan el cubo `RateLimiting:Challenges` (20 por hora por cuenta); el resto, `RateLimiting:Social`. Un reto en el que
no participas ni tienes una invitación vigente responde igual que uno inexistente: 404 `not_found`.

| Método | Ruta | Respuesta |
| --- | --- | --- |
| POST | `/challenges` | Cuerpo `{ title, startDate: "yyyy-MM-dd", timeZoneId (IANA), goalMinutes, inviteeIds }` → 201 `ChallengeDto` · 400 `validation_failed` / `invalid_time_zone` / `not_friends` · 409 `participant_limit` / `challenge_limit` · 429 |
| GET | `/challenges` | 200 `{ items: ChallengeSummaryDto[] }`: invitaciones vigentes, retos no terminados y los 20 terminados más recientes (incluidos cancelados) |
| GET | `/challenges/{id}` | 200 `ChallengeDto` (consolida si toca) · 404 |
| POST | `/challenges/{id}/invitations` | Cuerpo `{ accountIds }` → 200 `ChallengeDto` · 400 `validation_failed` / `not_friends` · 403 `forbidden` (no organizador) · 409 `challenge_started` / `challenge_ended` / `participant_limit` · 429 |
| DELETE | `/challenges/{id}/invitations/{accountId}` | 200 `ChallengeDto` (idempotente) · 403 · 409 `challenge_started` / `challenge_ended` |
| POST | `/challenges/{id}/accept` | Cuerpo `{ goalMinutes }` → 200 `ChallengeDto` (idempotente) · 404 · 409 `challenge_started` / `account_blocked` / `blocked_by_account` / `challenge_limit` |
| POST | `/challenges/{id}/decline` | 204 (idempotente) · 403 si ya participa · 404 |
| PUT | `/challenges/{id}/goal` | Cuerpo `{ goalMinutes }` → 200 `ChallengeDto` · 403 si no es participante activo · 409 `challenge_started` / `challenge_ended` |
| POST | `/challenges/{id}/leave` | 200 `ChallengeDto` (idempotente) · 403 si no participa · 409 `challenge_ended` |
| PUT | `/challenges/{id}/contributions/{deviceId}` | Cuerpo `{ sessions: [{ sessionId, startedAtUtc, durationSeconds }] }` (≤ 500, cuerpo ≤ 128 KB) → 200 `{ countedSeconds }` · 400 · 409 `challenge_not_started` / `submission_closed` |

- **Periodo:** `startUtc` = 00:00 local de `startDate` en `timeZoneId`; `endUtc` = 00:00 local 7 días después;
  `submissionClosesUtc` = fin + 48 h. Si las 00:00 no existen por un cambio de hora, se usa la primera hora válida
  posterior. `startDate` entre mañana y +30 días en esa zona. Solo se aceptan id IANA (`Europe/Madrid`), no de Windows.
- **Estados** (`pending`, `active`, `grading`, `succeeded`, `failed`, `cancelled`) derivados de la hora del servidor,
  sin tareas en segundo plano. La primera petición tras el inicio guarda la comprobación de participantes (menos de 2
  activos → `cancelled`, `not_enough_participants`; las invitaciones no aceptadas caducan) y la primera tras el cierre
  consolida en una transacción idempotente (segundos finales, resultado y nombres).
- **Límites:** 6 participantes por reto (organizador e invitaciones pendientes incluidos), 3 retos no terminados por
  cuenta (incluidos los aceptados), título de 1 a 60 caracteres, meta de 15 a 3000 minutos (se cambia hasta el inicio).
- **Contribuciones:** por dispositivo, el envío sustituye sus sesiones. La clave `(reto, cuenta, sesión)` ignora la
  misma sesión enviada desde otro dispositivo. Cuenta solo la parte dentro del periodo (sesión continua desde su
  inicio), la unión de solapes y como mucho la duración del periodo. `durationSeconds` 1–86 400; `startedAtUtc` no
  posterior a ahora + 5 min.
- **Bajas:** el organizador antes del inicio cancela el reto (`organizer_left`); tras el inicio, si no queda nadie
  activo, se cancela (`no_active_participants`). Tras el fin no se puede abandonar. Las bajas no cuentan en el resultado.
- **Visibilidad:** solo `accountId` y `displayName`; los `invited`, `declined` y `revoked` solo los ven el organizador y
  la propia persona. Orden: organizador primero y luego por incorporación o invitación (nunca por minutos).
- **Eliminar la cuenta** borra sus contribuciones y sus filas en retos no consolidados (cuenta como baja; si organizaba
  uno pendiente, se cancela) y anonimiza sus filas en los consolidados (`accountId` nulo, nombre guardado).

### Recuperación de la contraseña y confirmación del correo

- **Códigos:** 6 dígitos (`RandomNumberGenerator`), válidos 15 minutos, como mucho 5 intentos por código (al quinto
  fallo queda inservible). Tabla `EmailCodes` (migraciones `AccountEmailCodes` y `AccountEmailCodeLimits`): una fila por
  cuenta y finalidad (1 = recuperar la contraseña, 2 = confirmar el correo); solo se guarda el SHA-256 hex de
  `"{purpose}:{accountId}:{code}"`. Pedir otro sustituye al anterior; entre envíos hay una espera de 60 s por cuenta y
  finalidad (dentro de ella se responde igual y no se envía nada).
- **Topes por ventana de 1 h** (por cuenta y finalidad, desde el primer envío; `EmailCodes.LimitWindowMinutes`): como
  mucho 5 envíos (después, 202 sin enviar) y 10 intentos fallidos acumulados, que un reenvío no reinicia (después, toda
  verificación da `invalid_code` y no se envían códigos nuevos hasta que termina la ventana). Abrir una ventana nueva
  también respeta la espera de 60 s. Así, aunque el límite de `/auth/password-reset` sea por IP, desde muchas IP no se
  pueden probar más de unos 240 códigos al día por cuenta (0,024 % de acertar) ni enviarle más de 5 correos por hora; a
  cambio, quien conozca un correo puede bloquear su recuperación como mucho 1 h. Un código
  caducado o agotado conserva su fila (y los contadores) hasta que termina la ventana. Cada comprobación reserva su
  intento con una sola sentencia `UPDATE` antes de comparar: ni con peticiones simultáneas se supera ningún tope.
- **Recuperar:** `POST /auth/password-reset` responde 202 exista o no la cuenta. `/confirm` con un código correcto,
  en una transacción: guarda la contraseña nueva (8–128 caracteres), cambia `SecurityStamp`, pone
  `AccessFailedCount = 0` y `EmailConfirmed = true`, borra los códigos de la cuenta (los dos tipos) y revoca todas sus
  sesiones de refresco. Como el sello cambia, los tokens de acceso ya emitidos reciben 401 al momento (no hay que
  esperar a que caduquen): se cierra la sesión en todos los dispositivos. `LockoutEnd` no se toca. Un email sin cuenta
  responde `invalid_code`, como un código erróneo,
  caducado o agotado.
- **Confirmar el correo (opcional):** el alta encola un código tras confirmar su transacción (y empieza la espera de
  60 s). Nada exige tenerlo confirmado. `AuthResponse` y `MeResponse` incluyen `emailConfirmed`.
- **Envío:** los endpoints solo encolan (`IEmailOutbox`, cola en memoria de 200; si está llena, se descarta con un
  aviso). `EmailDispatcher` (servicio en segundo plano) envía con 3 intentos (esperas de 2 s y 8 s) y nunca registra
  el destinatario, el código ni el cuerpo: de un fallo solo registra el tipo de la excepción y los códigos SMTP, nunca
  su mensaje (MailKit puede incluir el destinatario). Los correos pendientes se pierden si la API se reinicia. Fuera de
  `Development`, arrancar sin `Email:Smtp:Host` registra un error (la API arranca igual) y `Security = None` impide
  arrancar.
- **En local:** sin `Email:Smtp:Host` (lo normal en `Development`) se usa `LogOnlyEmailSender`, que escribe el correo
  completo en la consola de `dotnet run`: busca «[Solo Development] Correo no enviado» y copia el código. Fuera de
  `Development` solo registra un aviso sin contenido. Para probar SMTP de verdad, define `Email:Smtp:*` y
  `Email:FromAddress` con `dotnet user-secrets` (nunca en `appsettings.Development.json`, que está en el repositorio).
- Límites: las dos rutas de `/auth/password-reset` usan el cubo por IP `RateLimiting:Auth`; `POST /me/email-confirmation`,
  `RateLimiting:EmailCodes` (5 por hora por cuenta); `/me/email-confirmation/confirm`, `RateLimiting:Social`.
- **Eliminar la cuenta** borra también sus códigos.

### Sesiones de refresco

- Cada acceso abre una familia (un dispositivo); cada renovación la rota y renueva la vigencia
  (`RefreshTokens:LifetimeDays`). Reutilizar un token ya rotado revoca toda la familia.
- Cada sesión guarda el resumen del `SecurityStamp` con el que se creó (`SecurityStampDigest`, el mismo que el claim
  `sst`): si el sello cambió (contraseña restablecida), la renovación falla y se revoca la familia. Así ni una sesión
  creada en plena carrera con un restablecimiento sobrevive a él, sea cual sea el aislamiento de la base (con
  `READ_COMMITTED_SNAPSHOT` de Azure SQL, una lectura no espera a la transacción del restablecimiento). Además, el
  acceso relee el `PasswordHash` tras verificar la contraseña: si cambió entretanto, vuelve a verificar contra el actual
  y responde `invalid_credentials` si ya no vale (un restablecimiento); un rehash simultáneo de la misma contraseña se
  acepta.
- **Rehash sin cerrar sesiones:** el acceso y la eliminación de cuenta verifican con `IPasswordHasher` (no con
  `UserManager.CheckPasswordAsync`, cuyo rehash cambia el `SecurityStamp`). Si el hash necesita rehacerse, se guarda solo
  el nuevo, con un `UPDATE` condicionado al anterior y sin tocar el sello: los demás dispositivos siguen conectados.
- Tope absoluto: una familia vive como mucho `RefreshTokens:MaxFamilyLifetimeDays` desde su creación
  (aunque se use a diario); después `refresh` devuelve `invalid_refresh_token` y hay que volver a entrar.
  La fecha de creación se deriva del `FamilyId` (UUID v7), sin columna adicional.
- Limpieza al entrar y al renovar (solo filas de esa cuenta, máximo 200 por petición): se borran las
  sesiones caducadas y las revocadas sin sucesor (cierre de sesión, familia revocada) hace más de 7 días.
  Las sesiones rotadas se conservan hasta su caducidad, porque son las que detectan que un token robado
  se usó antes que el legítimo.

### Bloqueo por intentos fallidos

Al quinto fallo la cuenta se bloquea 5 minutos (`locked_out`); un acierto reinicia el contador. El
contador y el bloqueo se actualizan con una única sentencia `UPDATE` atómica, así que los intentos
simultáneos cuentan todos y un acierto concurrente con un fallo nunca da 500.

### Alta

La cuenta y su primera sesión se guardan en una sola transacción (dentro de la estrategia de reintentos
de SQL Server): si la emisión de la sesión falla o se cancela, no queda una cuenta creada.

## Configuración

| Clave | Valor por defecto | Notas |
|---|---|---|
| `ConnectionStrings:Default` | — | Obligatoria. |
| `Database:Provider` | `SqlServer` | `SqlServer` o `Sqlite` (pensado para tests). |
| `Database:MigrateOnStartup` | `false` (`true` en Development) | Solo se respeta en `Development` y con SQL Server; en otros entornos se ignora con un aviso. |
| `Jwt:Issuer` / `Jwt:Audience` | `studyflow-api` / `studyflow-app` | |
| `Jwt:SigningKey` | — | **Secreto.** Mínimo 32 bytes; sin ella la API no arranca. Fuera de `Development` se rechaza la clave de desarrollo. |
| `Jwt:AccessTokenMinutes` | `15` | |
| `RefreshTokens:LifetimeDays` | `60` | Se renueva en cada rotación (1–365). |
| `RefreshTokens:MaxFamilyLifetimeDays` | `180` | Vida máxima de una familia; ≥ `LifetimeDays` (1–3650). |
| `RateLimiting:Auth:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `20` / `60` | `login` y `register`, por IP. |
| `RateLimiting:Session:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `60` / `60` | `refresh` y `logout`, por IP, cubo propio. |
| `RateLimiting:Invitations:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `10` / `60` | `POST /invitations`, por cuenta. |
| `RateLimiting:FriendRequests:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `10` / `60` | `POST /friend-requests`, por cuenta (frena la adivinación de códigos). |
| `RateLimiting:FriendRequestsByIp:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `30` / `60` | `POST /friend-requests`, por IP, encadenado con el cubo por cuenta. |
| `RateLimiting:Social:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `120` / `60` | Resto de endpoints sociales autenticados (incluidos `/me/privacy` y `/blocks`), por cuenta, un cubo común. |
| `RateLimiting:AccountDeletion:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `5` / `60` | `POST /me/delete`, por cuenta. |
| `RateLimiting:Reports:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `10` / `3600` | `POST /reports`, por cuenta. |
| `RateLimiting:Challenges:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `20` / `3600` | `POST /challenges` y `POST /challenges/{id}/invitations`, por cuenta. |
| `RateLimiting:EmailCodes:Enabled` / `PermitLimit` / `WindowSeconds` | `true` / `5` / `3600` | `POST /me/email-confirmation`, por cuenta. |
| `Email:FromAddress` | — | Remitente. Obligatoria si `Email:Smtp:Host` tiene valor (si no, la API no arranca). |
| `Email:FromName` | `StudyFlow` | Nombre del remitente. |
| `Email:Smtp:Host` | vacío | Con valor, se envía por SMTP (MailKit); vacío, los correos solo se registran (ver «Recuperación de la contraseña y confirmación del correo»). |
| `Email:Smtp:Port` / `Security` | `587` / `StartTls` | `Security`: `StartTls`, `SslOnConnect` (puerto 465) o `None` (sin cifrado; solo en `Development`: en otro entorno la API no arranca). |
| `Email:Smtp:UserName` / `Password` | vacíos | **`Password` es secreto** (en Azure, `Email__Smtp__Password`). Con usuario, la contraseña es obligatoria. |
| `Friends:MaxFriends` | `100` | Amistades por cuenta. |
| `Friends:MaxPendingOutgoingRequests` | `20` | Solicitudes enviadas pendientes por cuenta. |
| `Friends:InvitationLifetimeDays` | `7` | Vigencia del código (1–365). |
| `Friends:MaxBlocks` | `500` | Bloqueos por cuenta. |
| `Sharing:MaxPostsPerAccount` | `500` | Publicaciones por cuenta (orientativo). |
| `Sharing:RecentWeeklyGoals` | `20` | Metas semanales que devuelve `GET /me/posts`. |
| `Challenges:MaxParticipants` / `MaxOpenChallengesPerAccount` | `6` / `3` | Participantes por reto (con invitaciones pendientes) y retos no terminados por cuenta. |
| `Challenges:MinGoalMinutes` / `MaxGoalMinutes` / `TitleMaxLength` | `15` / `3000` / `60` | Meta y título. |
| `Challenges:MaxStartDaysAhead` / `SubmissionWindowHours` | `30` / `48` | Fecha de inicio máxima y ventana de envío tras el fin. |
| `Challenges:MaxSessionsPerSubmission` / `RecentFinished` | `500` / `20` | Sesiones por envío y retos terminados en `GET /challenges`. |
| `ForwardedHeaders:Enabled` | sin definir (automático) | Usa `X-Forwarded-For`/`X-Forwarded-Proto` del proxy. Sin valor: activo solo en Azure App Service (`WEBSITE_SITE_NAME`). Ver abajo. |
| `ForwardedHeaders:ForwardLimit` | `1` | Proxies de confianza delante (App Service: 1). |

En `Invitations`, `FriendRequests`, `FriendRequestsByIp`, `Social`, `AccountDeletion`, `Reports`, `EmailCodes` y `Challenges`,
`PermitLimit` debe ser ≥ 1 y `WindowSeconds` estar entre 1 y 86400; si no, la API no arranca.

### Cabeceras reenviadas (IP real del cliente)

Detrás de un proxy (Azure App Service), la conexión llega desde el front-end de Azure: sin cabeceras
reenviadas todos los clientes comparten el mismo cubo de límite y la redirección HTTPS ve siempre `http`.
Activado, el middleware se aplica el primero del pipeline (antes de HTTPS y del limitador) y solo acepta la
última entrada de `X-Forwarded-For` (`ForwardLimit = 1`), la que añade el proxy.

Cómo se decide (al arrancar se registra el valor efectivo y su origen):

| `ForwardedHeaders:Enabled` | `WEBSITE_SITE_NAME` | Resultado |
|---|---|---|
| `true` / `false` (explícito) | cualquiera | El valor explícito (siempre manda). |
| sin definir | presente (Azure App Service) | Activado. |
| sin definir | ausente | Desactivado. |

`WEBSITE_SITE_NAME` la define Azure App Service en todas sus instancias; no la definas a mano fuera de él.
Fuera de `Development`, si queda desactivado, la API registra un aviso al arrancar.

**Riesgo:** actívalo solo si hay un proxy de confianza delante que siempre añade esas cabeceras. Sin proxy,
cualquier cliente podría enviar su propio `X-Forwarded-For`, suplantar su IP y estrenar cubo en cada petición.
No uses además `ASPNETCORE_FORWARDEDHEADERS_ENABLED` (si vale `true`, sin distinguir mayúsculas, la API no
añade un segundo middleware y avisa al arrancar; cualquier otro valor se ignora, como hace ASP.NET Core).

### Azure App Service + Azure SQL

La infraestructura está en `infra/main.bicep` y los pasos de despliegue, en [`infra/README.md`](../../infra/README.md).
Con ella, la cadena de conexión usa la identidad administrada (sin contraseña) y `Jwt__SigningKey` es una referencia a
Key Vault.

Variables de la aplicación (configuración del App Service):

- `ConnectionStrings__Default`: cadena de conexión de Azure SQL (o una cadena de conexión `Default` de tipo SQLAzure).
- `Jwt__SigningKey`: clave aleatoria de al menos 32 bytes (p. ej. 64 caracteres generados). Mejor como referencia a Key Vault.
- `Jwt__Issuer` y `Jwt__Audience`: si se quieren valores distintos de los predeterminados (deben coincidir con lo que espera la app).
- `Email__FromAddress`, `Email__Smtp__Host`, `Email__Smtp__Port`, `Email__Smtp__Security`, `Email__Smtp__UserName` y
  `Email__Smtp__Password` (secreto, mejor como referencia a Key Vault) del proveedor SMTP elegido. Sin `Host`, los correos
  no se envían y se registra un aviso por cada uno.
- `ASPNETCORE_ENVIRONMENT=Production` (por defecto). Nunca `Development` en Azure.
- `ForwardedHeaders__Enabled`: no hace falta definirla. En App Service se activa sola (detecta
  `WEBSITE_SITE_NAME`) para que el límite por IP y la redirección HTTPS usen la IP y el esquema reales del
  cliente. Defínela solo para forzar un valor; `false` en App Service hace que todos los clientes compartan cubo.
- No definas `Database__MigrateOnStartup`: fuera de `Development` se ignora. Así el arranque no depende de que
  Azure SQL (que puede estar en pausa automática) responda a tiempo y no hay bucles de reinicio por migraciones.

Migraciones en Azure (antes de desplegar una versión con migraciones nuevas), con un script idempotente
que solo aplica lo que falte y se puede repetir sin riesgo:

```powershell
cd server/StudyFlow.Api
dotnet tool restore
dotnet tool run dotnet-ef migrations script --idempotent --output migrate.sql
# Ejecutar migrate.sql contra Azure SQL (sqlcmd, Azure Data Studio o una tarea de la pipeline).
# Si la base está en pausa, la primera conexión puede tardar ~1 minuto: reintentar si caduca.
```

Alternativa: `dotnet tool run dotnet-ef migrations bundle` y ejecutar el bundle con la cadena de conexión.

**Al aplicar `AccountEmailCodeLimits` se cierran todas las sesiones.** Las sesiones de refresco creadas antes de esa
migración no tienen `SecurityStampDigest` y ya no renuevan: cada dispositivo tendrá que volver a iniciar sesión (sus
tokens de acceso tampoco llevan el claim `sst`, así que reciben 401 al momento). Solo afecta a bases que ya tuvieran
cuentas (pruebas o staging); la API aún no está en producción.

Fuera de `Development` se activan HSTS y la redirección a HTTPS. No hay CORS (la app es nativa).

## Fuera de este tramo

Panel de moderación (los reportes se atienden con SQL)
y subida del historial de estudio.
