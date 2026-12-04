// Stage 1 — core: Log Analytics, Application Insights (workspace-based), Container Apps environment,
// ACR Basic, the shared user-assigned identity id-santa-factory and its AcrPull role.
// Other role assignments live next to the resource they grant access to (messaging/data/ai).
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

param location string = resourceGroup().location
param factoryResourceGroupName string = resourceGroup().name
param tags object = {}

@description('Log Analytics retention in days.')
param logRetentionDays int = 30

// TODO(decision): hard daily ingestion cap. Protects the ~4 EUR/day target (HANDOFF §12.6) but, if hit,
// telemetry stops until UTC midnight — health model goes Unknown. 3 GB/day assumed with sampling in the apps; -1 = no cap.
@description('Log Analytics daily cap in GB (-1 = unlimited).')
param logDailyCapGb int = 3

@description('Dynatrace OTLP base URL; empty = managed OpenTelemetry agent off. See README "Fan-out to Dynatrace".')
param dynatraceOtlpEndpoint string = ''
@secure()
param dynatraceApiToken string = ''

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: names.logAnalytics
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: logRetentionDays
    features: { enableLogAccessUsingOnlyResourcePermissions: true }
    // Cost guard for a personal subscription (HANDOFF §1: <= 110 EUR / month).
    workspaceCapping: { dailyQuotaGb: logDailyCapGb }
  }
}

resource appi 'Microsoft.Insights/components@2020-02-02' = {
  name: names.appInsights
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: law.id
    IngestionMode: 'LogAnalytics'
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: names.acr
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
    publicNetworkAccess: 'Enabled'
  }
}

resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: names.identity
  location: location
  tags: tags
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, uami.id, acrPullRoleId)
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Consumption-only environment. Logs go to Log Analytics with the classic destination so that
// ContainerAppSystemLogs_CL / ContainerAppConsoleLogs_CL exist (workbook + F2 evidence).
//
// Fan-out (hybrid): the apps keep the in-process Azure Monitor exporter (App Insights gets metrics, Live Metrics, app map),
// and the environment's managed OpenTelemetry agent forwards traces, logs and metrics to Dynatrace. The agent injects
// OTEL_EXPORTER_OTLP_ENDPOINT into every app; Factory.Shared adds an OTLP exporter when it sees it. App Insights is not a
// destination of the agent on purpose: via the agent it would not accept metrics, and the health model lives on them.
var dynatraceDestination = 'dynatrace-otlp'
var otelConfig = {
  destinationsConfiguration: {
    otlpConfigurations: [
      {
        name: dynatraceDestination
        endpoint: dynatraceOtlpEndpoint
        protocol: 'http'
        insecure: false
        headers: [ { key: 'Authorization', value: 'Api-Token ${dynatraceApiToken}' } ]
      }
    ]
  }
  tracesConfiguration: { destinations: [ dynatraceDestination ] }
  logsConfiguration: { destinations: [ dynatraceDestination ] }
  metricsConfiguration: { destinations: [ dynatraceDestination ] }
}

resource cae 'Microsoft.App/managedEnvironments@2026-03-02-preview' = {
  name: names.containerAppsEnv
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: law.properties.customerId
        sharedKey: law.listKeys().primarySharedKey
      }
    }
    ...(empty(dynatraceOtlpEndpoint) ? {} : { openTelemetryConfiguration: otelConfig })
    zoneRedundant: false
  }
}

output logAnalyticsId string = law.id
output appInsightsId string = appi.id
output acrName string = acr.name
output acrLoginServer string = acr.properties.loginServer
output identityId string = uami.id
output identityClientId string = uami.properties.clientId
output identityPrincipalId string = uami.properties.principalId
output containerAppsEnvId string = cae.id
output containerAppsDefaultDomain string = cae.properties.defaultDomain
