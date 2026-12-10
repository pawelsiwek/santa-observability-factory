// Stage `oagent`: Azure Copilot Observability Agent (preview) that correlates the factory's alerts
// (stage `alerts`) into Azure Monitor issues and investigates them. Exported from the portal setup
// and parameterised. Resource type and API version: Microsoft.Monitor/observabilityAgents@2026-05-01-preview.
//
//   tools/deploy.sh -s oagent
//
// Constraints (docs, public preview): the agent and its Azure Monitor workspace in the same region; at most
// 5 agents per subscription; CLI/Terraform unsupported (portal, ARM/Bicep only).
// TODO(decision): Sweden Central is offered by the portal but not listed for autonomous operations in the docs;
// switch agentLocation/monitoringAccount to West Europe if no issues appear.
targetScope = 'resourceGroup'

import { factoryNames, services } from 'modules/naming.bicep'

param agentName string = 'santa-observability'
param agentLocation string = 'swedencentral'
param factoryResourceGroupName string = 'rg-santa-factory'
@description('Azure Monitor workspace that stores the issues (same region as the agent).')
param monitoringAccountName string = 'santa-factory-workspace'
param monitoringAccountResourceGroup string = factoryResourceGroupName
@description('Also watch the otel-gateway collector app (exists only after stage gateway).')
param includeOtelGateway bool = true
@description('Run a deep investigation automatically on every agent-created issue (billable, up to 500 AAC each).')
param autoInvestigation bool = true
param tags object = {}

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var rg = '${subscription().id}/resourceGroups/${factoryResourceGroupName}/providers'

// Container Apps + the shared dependencies that carry AMBA alerts. Application Insights is not offered
// as a monitored resource type by the portal (preview), so it is not listed.
var monitored = concat(
  map(services, s => '${rg}/Microsoft.App/containerApps/${s}'),
  includeOtelGateway ? [ '${rg}/Microsoft.App/containerApps/otel-gateway' ] : [],
  [
    '${rg}/Microsoft.CognitiveServices/accounts/${names.ai}'
    '${rg}/Microsoft.DBforPostgreSQL/flexibleServers/${names.postgres}'
    '${rg}/Microsoft.ServiceBus/namespaces/${names.serviceBus}'
  ]
)

resource agent 'Microsoft.Monitor/observabilityAgents@2026-05-01-preview' = {
  name: agentName
  location: agentLocation
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    monitoringAccountId: resourceId(monitoringAccountResourceGroup, 'Microsoft.Monitor/accounts', monitoringAccountName)
    operations: [
      {
        type: 'IssueCreation'
        mode: 'Auto'
        instructions: loadTextContent('observability-agent-instructions.txt') // max 8192 characters
      }
      {
        type: 'Investigation'
        mode: autoInvestigation ? 'Auto' : 'Manual'
      }
    ]
  }
}

// TODO(decision): the portal names monitored resources with its own GUIDs; these use guid(agent, resource).
// Deploying over the portal-created agent adds a second entry per resource — delete the portal ones first
// (az resource delete --ids <agent id>/monitoredResources/<name>) or deploy this stage on a fresh environment.
// One at a time: the preview RP answers 429 when the portal/ARM creates them in parallel.
@batchSize(1)
resource monitoredResources 'Microsoft.Monitor/observabilityAgents/monitoredResources@2026-05-01-preview' = [for id in monitored: {
  parent: agent
  name: guid(agent.id, id)
  properties: {
    resourceId: id
    enabled: true
    isAutonomous: true
  }
}]

// Monitoring Contributor on the subscription: reads alerts and telemetry, writes issues (docs: simplest option).
module agentRole 'modules/sub-role-assignments.bicep' = {
  name: 'santa-oagent-roles'
  scope: subscription()
  params: {
    principalId: agent.identity.principalId
    roleDefinitionIds: [ '749f88d5-cbae-40b8-bcfc-e573ddc772fa' ] // Monitoring Contributor
  }
}

output agentPrincipalId string = agent.identity.principalId
