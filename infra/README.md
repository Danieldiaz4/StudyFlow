# Despliegue de la API en Azure

`main.bicep` crea en un grupo de recursos:

| Recurso | Nombre | Plan |
|---|---|---|
| App Service (Linux, .NET 10) | `studyflow-api-<sufijo>` | F1 (gratis) |
| Azure SQL (servidor + base `studyflow`) | `sql-studyflow-<sufijo>` | Serverless con la oferta gratuita (se pausa al agotarla, nunca cobra) |
| Key Vault | `kv-studyflow-<sufijo>` | Standard (céntimos al mes) |

**Sin contraseñas.** Azure SQL solo acepta cuentas de Microsoft Entra ID. La Web App entra en Azure SQL y en Key Vault con su
identidad administrada. El único secreto, la clave JWT, vive en Key Vault y la Web App lo lee como referencia
(`@Microsoft.KeyVault(...)`). La Web App solo puede leer y escribir datos; las migraciones las aplica la cuenta de administración.

**Límites de F1:** 60 min de CPU al día y sin *Always On*. La API se duerme sin tráfico y Azure SQL se pausa tras 60 min,
así que la primera petición tras un rato puede tardar casi un minuto.

## Primera vez

Todo en PowerShell, desde la raíz del repositorio.

1. Herramientas e inicio de sesión (reabre la terminal tras instalar):

   ```powershell
   winget install -e --id Microsoft.AzureCLI
   az login
   az bicep install
   ```

2. Variables (se usan en el resto de pasos):

   ```powershell
   $rg = "rg-studyflow"; $loc = "westeurope"
   $adminId = az ad signed-in-user show --query id -o tsv
   $adminUpn = az ad signed-in-user show --query userPrincipalName -o tsv
   $myIp = Invoke-RestMethod https://api.ipify.org
   ```

3. Infraestructura (`what-if` enseña lo que se va a crear sin crear nada):

   ```powershell
   az group create -n $rg -l $loc
   az deployment group what-if -g $rg -f infra/main.bicep -p adminLogin=$adminUpn adminObjectId=$adminId clientIp=$myIp
   az deployment group create -g $rg -n studyflow -f infra/main.bicep -p adminLogin=$adminUpn adminObjectId=$adminId clientIp=$myIp
   $out = az deployment group show -g $rg -n studyflow --query properties.outputs | ConvertFrom-Json
   $app = $out.appName.value; $kv = $out.keyVaultName.value; $sqlFqdn = $out.sqlServerFqdn.value
   ```

4. Clave JWT en Key Vault (si responde `Forbidden`, el permiso aún se está propagando: espera 2–3 min y repite):

   ```powershell
   $b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
   az keyvault secret set --vault-name $kv -n JwtSigningKey --value ([Convert]::ToBase64String($b)) --output none
   ```

5. Acceso de la Web App a la base: en el portal, abre la base `studyflow` → **Query editor** → entra con tu cuenta y ejecuta
   [`sql/grant-app-access.sql`](sql/grant-app-access.sql) con el nombre real de la Web App (`$app`).

6. Migraciones con tu cuenta de Entra ID (usa la sesión de `az login`):

   ```powershell
   Push-Location server/StudyFlow.Api
   dotnet tool restore
   dotnet tool run dotnet-ef database update --connection "Server=tcp:$sqlFqdn,1433;Database=studyflow;Authentication=Active Directory Default;Encrypt=True;Connection Timeout=60;"
   Pop-Location
   ```

   Si la base está en pausa, la primera conexión puede caducar: repite el comando. Si Visual Studio tiene iniciada
   otra cuenta de Microsoft, `Active Directory Default` podría usarla antes que la de `az login`.

## Cada despliegue

```powershell
dotnet publish server/StudyFlow.Api -c Release -o artifacts/api
Compress-Archive -Path artifacts/api/* -DestinationPath artifacts/api.zip -Force
az webapp deploy -g $rg -n $app --src-path artifacts/api.zip --type zip
Invoke-RestMethod "https://$app.azurewebsites.net/health"
```

`/health` debe responder `Healthy`. Si hay migraciones nuevas, aplica el paso 6 antes de publicar.

Para que la app use esta API, compílala con su dirección (sin ella, Release no tiene servidor):

```powershell
dotnet build StudyFlow.csproj -f net10.0-android -c Release -p:ApiBaseUrl=https://$app.azurewebsites.net/
```

Para que sea la opción por defecto en Release, añade esa URL como valor de `ApiBaseUrl` en `StudyFlow.csproj`.

Si no arranca, mira el registro:

```powershell
az webapp log config -g $rg -n $app --docker-container-logging filesystem
az webapp log tail -g $rg -n $app
```

## Correo (opcional)

Sin SMTP, la API funciona pero no envía los códigos de recuperación de la contraseña ni de confirmación del correo.
Para activarlo, guarda la contraseña SMTP en Key Vault (`SmtpPassword`) y añade `Email__FromAddress`, `Email__Smtp__Host`,
`Email__Smtp__UserName` y `Email__Smtp__Password=@Microsoft.KeyVault(VaultName=<kv>;SecretName=SmtpPassword)` a la
configuración de la Web App (mejor en `main.bicep`, para que no se pierda al volver a desplegar).

## Pendiente

- GitHub Actions: CI (compilar y tests) y CD (migraciones + despliegue con OIDC) cuando el repositorio esté en GitHub.
- Application Insights.
