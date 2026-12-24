// cafe-preorder on Azure Container Apps.
//
//   Internet -> web (nginx, external ingress) -> api (internal ingress, 1 replica) -> PostgreSQL Flexible Server
//
// Deploy once with infra/deploy.ps1. After that, CI only swaps container images.

targetScope = 'resourceGroup'

@description('Azure region.')
param location string = resourceGroup().location

@description('Short name used in resource names.')
param name string = 'cafepreorder'

@description('PostgreSQL administrator password.')
@secure()
param postgresPassword string

@description('Password for the seeded demo staff users.')
@secure()
param seedStaffPassword string

@description('API image. A public placeholder until CI pushes the first real image.')
param apiImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Web image. A public placeholder until CI pushes the first real image.')
param webImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

var suffix = uniqueString(resourceGroup().id)
var postgresUser = 'cafeadmin'
var apiAppName = 'ca-${name}-api'
var tags = { app: name }

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${name}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    // A cap keeps a demo cheap. When it is hit, ingestion stops until the daily reset without any error.
    workspaceCapping: { dailyQuotaGb: json('0.5') }
  }
}

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'acr${name}${suffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

// The apps pull images with this identity, so no registry password exists anywhere.
resource pullIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${name}-pull'
  location: location
  tags: tags
}

var acrPullRole = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')

resource pullAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, pullIdentity.id, acrPullRole)
  scope: registry
  properties: {
    roleDefinitionId: acrPullRole
    principalId: pullIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2023-12-01-preview' = {
  name: 'psql-${name}-${suffix}'
  location: location
  tags: tags
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '16'
    administratorLogin: postgresUser
    administratorLoginPassword: postgresPassword
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    network: { publicNetworkAccess: 'Enabled' }
  }
}

// Allows connections from Azure services only (0.0.0.0 is Azure's special value). TLS is required by default.
// A production setup would use VNet integration and a private endpoint instead.
resource postgresAzureAccess 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2023-12-01-preview' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2023-12-01-preview' = {
  parent: postgres
  name: 'cafepreorder'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${name}'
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

var registryConfig = [
  {
    server: registry.properties.loginServer
    identity: pullIdentity.id
  }
]

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: apiAppName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${pullIdentity.id}': {} }
  }
  dependsOn: [ pullAssignment, database, postgresAzureAccess ]
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      // Internal: reachable only from the web app inside the environment, never from the internet.
      ingress: { external: false, targetPort: 8080, transport: 'http', allowInsecure: true }
      registries: registryConfig
      secrets: [
        {
          name: 'db-connection'
          value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=cafepreorder;Username=${postgresUser};Password=${postgresPassword};SSL Mode=Require'
        }
        { name: 'seed-staff-password', value: seedStaffPassword }
      ]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'ConnectionStrings__Default', secretRef: 'db-connection' }
            { name: 'Seed__StaffPassword', secretRef: 'seed-staff-password' }
            { name: 'Seed__Demo', value: 'true' }
            { name: 'Database__MigrateOnStartup', value: 'true' }
            { name: 'RateLimiting__OrdersPerMinute', value: '10' }
            // nginx in the web app puts the real client address in this header (see web/nginx).
            { name: 'ForwardedHeaders__ForHeaderName', value: 'X-Client-IP' }
          ]
          probes: [
            { type: 'Liveness', httpGet: { path: '/healthz', port: 8080 }, periodSeconds: 30 }
            { type: 'Readiness', httpGet: { path: '/readyz', port: 8080 }, periodSeconds: 10, failureThreshold: 6 }
          ]
        }
      ]
      // One replica: SignalR groups live in memory. Scaling out needs Azure SignalR Service or a Redis backplane.
      // Zero when idle keeps the demo cheap; the first request after a quiet spell waits for a cold start.
      scale: { minReplicas: 0, maxReplicas: 1 }
    }
  }
}

resource web 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-${name}-web'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${pullIdentity.id}': {} }
  }
  dependsOn: [ pullAssignment ]
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'auto', allowInsecure: false }
      registries: registryConfig
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            // Apps in one Container Apps environment reach each other by app name.
            { name: 'API_UPSTREAM', value: 'http://${apiAppName}' }
          ]
        }
      ]
      scale: { minReplicas: 0, maxReplicas: 2 }
    }
  }
}

output webUrl string = 'https://${web.properties.configuration.ingress.fqdn}'
output registryLoginServer string = registry.properties.loginServer
output registryName string = registry.name
output apiAppName string = api.name
output webAppName string = web.name
output pullIdentityId string = pullIdentity.id
