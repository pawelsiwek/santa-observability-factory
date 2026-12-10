// Subscription-scope entry point. Creates both resource groups (and the budget) and deploys one stage
// or all of them. tools/deploy.ps1 calls it once per stage (-Stage core|messaging|data|ai|apps|observability|agent),
// because images must be built between `ai` and `apps` and the Postgres role created after `data`.
// Every stage file derives names from infra/modules/naming.bicep, so a stage only needs the earlier
// stages to exist — not their outputs.
//
//   az deployment sub create -l swedencentral -f infra/main.bicep -p infra/main.parameters.json -p stage=core ...
targetScope = 'subscription'

@allowed([ 'core', 'messaging', 'data', 'ai', 'apps', 'gateway', 'observability', 'alerts', 'oagent', 'agent', 'all' ])
@description('"all" deploys core→apps (+observability/agent if their flags are set) and assumes images already exist in ACR.')
param stage string = 'all'

param location string = 'swedencentral'
param factoryResourceGroupName string = 'rg-santa-factory'
param observabilityResourceGroupName string = 'rg-santa-observability'
param tags object = {
  workload: 'santa-observable-factory'
  event: 'festive-tech-calendar-2026'
}

// deployer (Postgres Entra admin, blob + OpenAI data access for the tools/gen-*.ps1 scripts)
param deployerObjectId string
param deployerPrincipalName string
@allowed([ 'User', 'ServicePrincipal', 'Group' ])
param deployerPrincipalType string = 'User'

// data
param postgresSkuName string = 'Standard_B1ms'
@allowed([ 'Burstable', 'GeneralPurpose', 'MemoryOptimized' ])
param postgresSkuTier string = 'Burstable'
param postgresLocation string = location

// ai
param aiLocation string = location
param chatModelName string = 'gpt-4.1-mini'
param chatModelVersion string = '2025-04-14'
param imageModelName string = 'gpt-image-2.5-sunburst'
param imageModelVersion string = '2026-09-08'
param deployMaiImage bool = true
param maiImageModelName string = 'MAI-Image-2.6-Flash'
param maiImageModelVersion string = '2026-07-31'
param maiImageCapacity int = 1
param imageCapacity int = 2

// apps
param imageTag string = 'latest'
param turnstileSiteKey string = ''
@secure()
param turnstileSecret string = ''
@secure()
@description('Required for the apps stage (deploy.ps1 generates one).')
param elfWriterKey string = ''

// telemetry fan-out
@description('Dynatrace OTLP base URL (https://<tenant>.live.dynatrace.com/api/v2/otlp). Stage gateway: second destination of the otel-gateway collector. Stage core with managedOtelAgent: the Container Apps managed OpenTelemetry agent. Empty = off.')
param dynatraceOtlpEndpoint string = ''
@secure()
@description('Dynatrace ingest token (openTelemetryTrace.ingest, metrics.ingest, logs.ingest).')
param dynatraceApiToken string = ''
@description('Stage core only: configure the managed OpenTelemetry agent on the environment with Dynatrace as destination (alternative to the otel-gateway collector).')
param managedOtelAgent bool = false
@description('Stage gateway: native OTLP metrics ingestion URL of the Azure Monitor Workspace (README "OpenTelemetry gateway").')
param amwOtlpMetricsEndpoint string = ''
@description('Stage apps: point every service at the otel-gateway collector. deploy.sh sets this when the gateway exists.')
param otlpGateway bool = false

// observability / agent
param deployObservabilityWithAll bool = false
param deployAgentWithAll bool = false
param deployServiceGroup bool = true
param enableSli bool = false
@description('Stage alerts: e-mail receivers of the action group attached to the AMBA alert rules. Empty = no action group.')
param alertEmails array = []

// budget
param budgetAmount int = 100
param budgetStartDate string = '2026-12-01'
param budgetContactEmails array = []

var run = {
  core: stage == 'core' || stage == 'all'
  messaging: stage == 'messaging' || stage == 'all'
  data: stage == 'data' || stage == 'all'
  ai: stage == 'ai' || stage == 'all'
  apps: stage == 'apps' || stage == 'all'
  gateway: stage == 'gateway'
  observability: stage == 'observability' || (stage == 'all' && deployObservabilityWithAll)
  alerts: stage == 'alerts' || (stage == 'all' && deployObservabilityWithAll)
  oagent: stage == 'oagent'
  agent: stage == 'agent' || (stage == 'all' && deployAgentWithAll)
}

resource factoryRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: factoryResourceGroupName
  location: location
  tags: tags
}

resource observabilityRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: observabilityResourceGroupName
  location: location
  tags: tags
}

module budget 'modules/budget.bicep' = if (run.core) {
  name: 'santa-budget'
  params: {
    amount: budgetAmount
    startDate: budgetStartDate
    contactEmails: budgetContactEmails
  }
}

module core 'core.bicep' = if (run.core) {
  name: 'santa-core'
  scope: factoryRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    dynatraceOtlpEndpoint: managedOtelAgent ? dynatraceOtlpEndpoint : ''
    dynatraceApiToken: managedOtelAgent ? dynatraceApiToken : ''
  }
}

module messaging 'messaging.bicep' = if (run.messaging) {
  name: 'santa-messaging'
  scope: factoryRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
  }
  dependsOn: [ core ]
}

module data 'data.bicep' = if (run.data) {
  name: 'santa-data'
  scope: factoryRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    deployerObjectId: deployerObjectId
    deployerPrincipalName: deployerPrincipalName
    deployerPrincipalType: deployerPrincipalType
    postgresSkuName: postgresSkuName
    postgresSkuTier: postgresSkuTier
    postgresLocation: postgresLocation
  }
  dependsOn: [ core ]
}

module ai 'ai.bicep' = if (run.ai) {
  name: 'santa-ai'
  scope: factoryRg
  params: {
    aiLocation: aiLocation
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    deployerObjectId: deployerObjectId
    deployerPrincipalType: deployerPrincipalType
    imageCapacity: imageCapacity
    chatModelName: chatModelName
    chatModelVersion: chatModelVersion
    imageModelName: imageModelName
    imageModelVersion: imageModelVersion
    deployMaiImage: deployMaiImage
    maiImageModelName: maiImageModelName
    maiImageModelVersion: maiImageModelVersion
    maiImageCapacity: maiImageCapacity
  }
  dependsOn: [ core ]
}

module apps 'apps.bicep' = if (run.apps) {
  name: 'santa-apps'
  scope: factoryRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    imageTag: imageTag
    turnstileSiteKey: turnstileSiteKey
    turnstileSecret: turnstileSecret
    elfWriterKey: elfWriterKey
    otlpFanOut: managedOtelAgent && !empty(dynatraceOtlpEndpoint)
    otlpGateway: otlpGateway
  }
  dependsOn: [ core, messaging, data, ai ]
}

module gateway 'otel-gateway.bicep' = if (run.gateway) {
  name: 'santa-otel-gateway'
  scope: factoryRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    amwOtlpMetricsEndpoint: amwOtlpMetricsEndpoint
    dynatraceOtlpEndpoint: dynatraceOtlpEndpoint
    dynatraceApiToken: dynatraceApiToken
  }
}

module observability 'observability.bicep' = if (run.observability) {
  name: 'santa-observability'
  scope: observabilityRg
  params: {
    location: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    deployServiceGroup: deployServiceGroup
    enableSli: enableSli
  }
  dependsOn: [ apps ]
}

module alerts 'alerts.bicep' = if (run.alerts) {
  name: 'santa-alerts'
  scope: observabilityRg
  params: {
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
    alertEmails: alertEmails
  }
  dependsOn: [ apps ]
}

module oagent 'observability-agent.bicep' = if (run.oagent) {
  name: 'santa-oagent'
  scope: observabilityRg
  params: {
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
  }
}

module agent 'agent.bicep' = if (run.agent) {
  name: 'santa-agent'
  scope: observabilityRg
  params: {
    agentLocation: location
    factoryResourceGroupName: factoryResourceGroupName
    tags: tags
  }
  dependsOn: [ observability ]
}

output factoryResourceGroup string = factoryRg.name
output observabilityResourceGroup string = observabilityRg.name
output acrName string = run.core ? core!.outputs.acrName : ''
output lettersWebUrl string = run.apps ? apps!.outputs.lettersWebUrl : ''
output lettersApiUrl string = run.apps ? apps!.outputs.lettersApiUrl : ''
