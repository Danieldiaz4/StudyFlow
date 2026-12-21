// Infraestructura de la API de StudyFlow en un grupo de recursos:
// App Service F1 (Linux, .NET 10) + Azure SQL (oferta gratuita, serverless) + Key Vault.
// Sin contraseñas: la API entra en Azure SQL y en Key Vault con su identidad administrada, y Azure SQL
// solo acepta cuentas de Microsoft Entra ID. Pasos completos en infra/README.md.

targetScope = 'resourceGroup'

@description('Región de todos los recursos.')
param location string = resourceGroup().location

@description('Sufijo único de los nombres (por defecto, derivado del grupo de recursos).')
@maxLength(8)
param suffix string = take(uniqueString(resourceGroup().id), 8)

@description('Correo (UPN) de tu cuenta de Entra ID: tendrá la administración de Azure SQL.')
param adminLogin string

@description('Object ID de tu cuenta de Entra ID (az ad signed-in-user show --query id -o tsv).')
param adminObjectId string

@description('IP pública de tu PC para aplicar migraciones. Vacía = sin regla.')
param clientIp string = ''

var appName = 'studyflow-api-${suffix}'
var planName = 'plan-studyflow-${suffix}'
var sqlServerName = 'sql-studyflow-${suffix}'
var databaseName = 'studyflow'
var keyVaultName = 'kv-studyflow-${suffix}'
var jwtSecretName = 'JwtSigningKey'

// Roles integrados de Azure.
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
var keyVaultSecretsOfficerRoleId = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'

// ---------- Azure SQL ----------

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: sqlServerName
  location: location
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      principalType: 'User'
      login: adminLogin
      sid: adminObjectId
      tenantId: subscription().tenantId
      azureADOnlyAuthentication: true
    }
  }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: databaseName
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    // Oferta gratuita: al agotar la cuota mensual la base se pausa hasta el mes siguiente (nunca se cobra).
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    autoPauseDelay: 60
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368
    requestedBackupStorageRedundancy: 'Local'
  }
}

// App Service (plan gratuito, sin red virtual) llega a Azure SQL por esta regla.
resource allowAzureServices 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource allowClient 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = if (!empty(clientIp)) {
  parent: sqlServer
  name: 'ClienteMigraciones'
  properties: {
    startIpAddress: clientIp
    endIpAddress: clientIp
  }
}

// ---------- Key Vault ----------

resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: keyVaultName
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

// Tú puedes crear y cambiar secretos (la clave JWT se crea una vez con az keyvault secret set).
resource adminSecretsOfficer 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, adminObjectId, keyVaultSecretsOfficerRoleId)
  scope: keyVault
  properties: {
    principalId: adminObjectId
    principalType: 'User'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsOfficerRoleId)
  }
}

// ---------- App Service ----------

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: planName
  location: location
  kind: 'linux'
  sku: {
    name: 'F1'
    tier: 'Free'
  }
  properties: {
    reserved: true
  }
}

resource app 'Microsoft.Web/sites@2023-12-01' = {
  name: appName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet StudyFlow.Api.dll'
      alwaysOn: false // F1 no lo permite: la API se duerme sin tráfico.
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      appSettings: [
        {
          name: 'ASPNETCORE_ENVIRONMENT'
          value: 'Production'
        }
        {
          name: 'Jwt__SigningKey'
          value: '@Microsoft.KeyVault(VaultName=${keyVault.name};SecretName=${jwtSecretName})'
        }
      ]
      connectionStrings: [
        {
          name: 'Default'
          type: 'SQLAzure'
          // Sin contraseña: identidad administrada de la Web App (usuario creado con infra/sql/grant-app-access.sql).
          connectionString: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=${databaseName};Authentication=Active Directory Managed Identity;Encrypt=True;Connection Timeout=60;'
        }
      ]
    }
  }
}

// La Web App solo puede leer secretos.
resource appSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, app.id, keyVaultSecretsUserRoleId)
  scope: keyVault
  properties: {
    principalId: app.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
  }
}

output appName string = app.name
output appUrl string = 'https://${app.properties.defaultHostName}'
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output databaseName string = databaseName
output keyVaultName string = keyVault.name
