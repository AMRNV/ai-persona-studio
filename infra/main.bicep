// Persona Studio — Azure resources (ADR-0001, ADR-0002, ADR-0003).
// SFW only: NSFW media and text live in Amazon S3, never in this subscription.
//
//   az group create -n rg-persona-studio -l canadacentral
//   az deployment group create -g rg-persona-studio -f infra/main.bicep -p infra/main.bicepparam
//
// After the first deploy, see infra/README.md for the one-time SQL user and Key Vault secrets.

targetScope = 'resourceGroup'

@description('Azure region. Canada Central keeps data in Canada.')
param location string = resourceGroup().location

@description('Region for Azure SQL only. New subscriptions are sometimes refused SQL servers in Canada Central ("RegionDoesNotAllowProvisioning"); canadaeast keeps data in Canada.')
param sqlLocation string = location

@description('Short prefix for resource names.')
@maxLength(10)
param prefix string = 'persona'

@description('Entra ID object ID of the operator (SQL admin, Key Vault admin).')
param operatorObjectId string

@description('Display name or UPN of the operator, shown as the SQL Entra admin.')
param operatorLogin string

@description('Web console image. The placeholder lets the first deploy succeed before CI pushes images.')
param webImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Worker image.')
param workerImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Container registry server for private images (e.g. ghcr.io); empty for public images.')
param registryServer string = ''

@description('Registry username; the password is read from the Key Vault secret "registry-password".')
param registryUsername string = ''

@description('SageMaker async endpoint of the GPU worker (infra/aws/gpu.yaml); empty keeps the mock GPU.')
param gpuEndpointName string = 'persona-studio-gpu'

@description('Bedrock model for safety layer 2 (ADR-0006). Temporarily a "us." profile (needs BedrockUsRouting=true on the AWS stack); prefer a "ca." profile so prompts stay in Canada. Switch to ca.anthropic.claude-haiku-5-5 once the account has Anthropic access.')
param safetyModel string = 'us.moonshotai.kimi-k3.1'

@description('Bedrock model for drafting characters in the wizard. Switch to ca.anthropic.claude-sonnet-5-5 once the account has Anthropic access.')
param draftingModel string = 'us.moonshotai.kimi-k3.1'

var suffix = uniqueString(resourceGroup().id)
var tags = { app: 'persona-studio' }

// Built-in role definition IDs.
var roles = {
  blobDataContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  queueDataContributor: '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
  keyVaultSecretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  keyVaultSecretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
  keyVaultCryptoServiceEncryptionUser: 'e147488a-f6f5-4113-8e2d-b22465e65bf6'
}

// ---------- Monitoring ----------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${prefix}-logs-${suffix}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${prefix}-ai-${suffix}'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

// ---------- Identity ----------

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${prefix}-id-${suffix}'
  location: location
  tags: tags
}

// ---------- Key Vault ----------

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: take('${prefix}-kv-${suffix}', 24)
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    enablePurgeProtection: true
    publicNetworkAccess: 'Enabled'
  }
}

resource vaultAppRead 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, roles.keyVaultSecretsUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsUser)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource vaultOperator 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, operatorObjectId, roles.keyVaultSecretsOfficer)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsOfficer)
    principalId: operatorObjectId
    principalType: 'User'
  }
}

// ---------- Storage (SFW media, job queues) ----------

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: take('${prefix}st${suffix}', 24)
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false // managed identity + user-delegation SAS only
    supportsHttpsTrafficOnly: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    deleteRetentionPolicy: { enabled: true, days: 7 }
  }
}

resource sfwContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'sfw-media'
  properties: { publicAccess: 'None' }
}

// ASP.NET Core data-protection keys (sign-in cookies, anti-forgery), wrapped by the Key Vault key below, so
// sign-ins survive restarts and scale to zero.
resource keysContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'dataprotection'
  properties: { publicAccess: 'None' }
}

resource dataProtectionKey 'Microsoft.KeyVault/vaults/keys@2023-07-01' = {
  parent: vault
  name: 'dataprotection'
  properties: {
    kty: 'RSA'
    keySize: 2048
    keyOps: ['wrapKey', 'unwrapKey']
  }
}

resource dataProtectionKeyRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: dataProtectionKey
  name: guid(dataProtectionKey.id, identity.id, roles.keyVaultCryptoServiceEncryptionUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultCryptoServiceEncryptionUser)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource queueService 'Microsoft.Storage/storageAccounts/queueServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource jobsQueue 'Microsoft.Storage/storageAccounts/queueServices/queues@2023-05-01' = {
  parent: queueService
  name: 'generation-jobs'
}

resource blobRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, roles.blobDataContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobDataContributor)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource queueRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, roles.queueDataContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.queueDataContributor)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------- Azure SQL (free offer, Entra-only auth) ----------

resource sql 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: '${prefix}-sql-${suffix}'
  location: sqlLocation
  tags: tags
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      login: operatorLogin
      sid: operatorObjectId
      tenantId: subscription().tenantId
      principalType: 'User'
    }
  }
}

resource sqlAllowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sql
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sql
  name: 'PersonaStudio'
  location: sqlLocation
  tags: tags
  sku: { name: 'GP_S_Gen5_2', tier: 'GeneralPurpose', family: 'Gen5', capacity: 2 }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause' // never bills past the free allowance
    autoPauseDelay: 60
    minCapacity: json('0.5')
    requestedBackupStorageRedundancy: 'Local'
  }
}

// ---------- Container Apps ----------

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${prefix}-env-${suffix}'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

var sqlConnectionString = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${database.name};Authentication=Active Directory Managed Identity;User Id=${identity.properties.clientId};Encrypt=True;'

// Non-secret settings only. Secrets (S3 keys, LLM keys, Meta app secret, operator password) are read
// by the app itself from Key Vault, as names like "Storage--NsfwS3SecretKey".
var gpuEnv = empty(gpuEndpointName) ? [] : [
  { name: 'Gpu__Provider', value: 'SageMaker' }
  { name: 'Gpu__EndpointName', value: gpuEndpointName }
  { name: 'Gpu__Region', value: 'ca-central-1' }
]
var chatEnv = [
  { name: 'ChatModels__Provider', value: 'Bedrock' }
  { name: 'ChatModels__Region', value: 'ca-central-1' }
  { name: 'ChatModels__Roles__SafetyClassifier__Model', value: safetyModel }
  { name: 'ChatModels__Roles__SafetyClassifier__MaxTokens', value: '2000' }
  { name: 'ChatModels__Roles__Drafting__Model', value: draftingModel }
  { name: 'ChatModels__Roles__Drafting__MaxTokens', value: '8000' }
]
var sharedEnv = concat(gpuEnv, chatEnv, [
  { name: 'AZURE_CLIENT_ID', value: identity.properties.clientId }
  { name: 'KeyVault__Uri', value: vault.properties.vaultUri }
  { name: 'ConnectionStrings__PersonaStudio', value: sqlConnectionString }
  { name: 'Providers__Mode', value: 'Real' }
  { name: 'Storage__SfwBlobServiceUri', value: storage.properties.primaryEndpoints.blob }
  { name: 'Storage__NsfwS3Region', value: 'ca-central-1' }
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
])

var registries = empty(registryServer) ? [] : [
  {
    server: registryServer
    username: registryUsername
    passwordSecretRef: 'registry-password'
  }
]

var registrySecrets = empty(registryServer) ? [] : [
  {
    name: 'registry-password'
    keyVaultUrl: '${vault.properties.vaultUri}secrets/registry-password'
    identity: identity.id
  }
]

resource web 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${prefix}-web'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single' // required for sticky sessions
      ingress: {
        external: true
        targetPort: 8080
        allowInsecure: false
        stickySessions: { affinity: 'sticky' } // Blazor Server circuits
      }
      registries: registries
      secrets: registrySecrets
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          // The web app applies EF migrations at start-up (idempotent); the worker waits for the tables.
          env: concat(sharedEnv, [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'Database__MigrateOnStartup', value: 'true' }
            { name: 'DataProtection__BlobUri', value: '${storage.properties.primaryEndpoints.blob}${keysContainer.name}/keys.xml' }
            { name: 'DataProtection__KeyUri', value: dataProtectionKey.properties.keyUri }
          ])
          probes: [
            { type: 'Liveness', httpGet: { path: '/healthz', port: 8080 }, periodSeconds: 30 }
          ]
        }
      ]
      // Scale to zero when nobody is using the console; first request takes a few seconds.
      scale: { minReplicas: 0, maxReplicas: 1 }
    }
  }
  dependsOn: [vaultAppRead, blobRole, dataProtectionKeyRole]
}

resource worker 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${prefix}-worker'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      registries: registries
      secrets: registrySecrets
    }
    template: {
      containers: [
        {
          name: 'worker'
          image: workerImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: concat(sharedEnv, [{ name: 'DOTNET_ENVIRONMENT', value: 'Production' }])
        }
      ]
      // One small always-on replica. Idle, it watches the generation-jobs queue, not the database, so the
      // serverless database can auto-pause; the web app posts a wake message when generation is requested.
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [vaultAppRead, blobRole, queueRole]
}

output webUrl string = 'https://${web.properties.configuration.ingress.fqdn}'
output keyVaultName string = vault.name
output sqlServer string = sql.properties.fullyQualifiedDomainName
output identityName string = identity.name
output storageAccount string = storage.name
