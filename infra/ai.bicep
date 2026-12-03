// Stage 4 — AI: Azure AI Foundry (AIServices) account + project, deployments gpt-4o-mini and
// gpt-image-1, Content Safety on the same account. Local (key) auth disabled — Entra only.
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

@description('Region for the AI account. gpt-image-1 GlobalStandard is not offered everywhere.')
// TODO(decision): verify gpt-image-1 availability (and access approval) in swedencentral on day one; else set aiLocation (e.g. polandcentral / westus3).
param aiLocation string = resourceGroup().location
param factoryResourceGroupName string = resourceGroup().name
param tags object = {}

@description('Object id of the deployer; gets Cognitive Services OpenAI User for tools/gen-*.ps1.')
param deployerObjectId string = ''

@allowed([ 'User', 'ServicePrincipal', 'Group' ])
param deployerPrincipalType string = 'User'

// TODO(decision): model versions — verify they are not retired at deploy time (az cognitiveservices model list -l <region>).
param chatModelVersion string = '2024-07-18'
@description('gpt-4o-mini capacity in thousands of tokens per minute.')
param chatCapacity int = 50
param imageModelVersion string = '2025-04-15'
@description('gpt-image-1 capacity units. F1 drops this to 1; the SRE agent raises it back.')
param imageCapacity int = 2

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var openAiUserRoleId = '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd' // Cognitive Services OpenAI User
var cogUserRoleId = 'a97b65f3-24c7-4388-baec-2e87135dc908' // Cognitive Services User (Content Safety)

resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: names.identity
}

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.logAnalytics
}

resource ai 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: names.ai
  location: aiLocation
  tags: tags
  kind: 'AIServices'
  sku: { name: 'S0' }
  identity: { type: 'SystemAssigned' }
  properties: {
    customSubDomainName: names.ai
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
    allowProjectManagement: true
    networkAcls: { defaultAction: 'Allow' }
  }
}

resource project 'Microsoft.CognitiveServices/accounts/projects@2025-06-01' = {
  parent: ai
  name: names.aiProject
  location: aiLocation
  identity: { type: 'SystemAssigned' }
  properties: {
    displayName: 'Santa Observable Factory'
    description: 'Elf reader (gpt-4o-mini) and workshop painter (gpt-image-1).'
  }
}

resource chat 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: ai
  name: names.chatDeployment
  sku: { name: 'GlobalStandard', capacity: chatCapacity }
  properties: {
    model: { format: 'OpenAI', name: 'gpt-4o-mini', version: chatModelVersion }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
    raiPolicyName: 'Microsoft.DefaultV2'
  }
}

// Deployments on one account must be created serially.
resource image 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: ai
  name: names.imageDeployment
  sku: { name: 'GlobalStandard', capacity: imageCapacity }
  properties: {
    model: { format: 'OpenAI', name: 'gpt-image-1', version: imageModelVersion }
    versionUpgradeOption: 'NoAutoUpgrade'
    raiPolicyName: 'Microsoft.DefaultV2'
  }
  dependsOn: [ chat ]
}

resource openAiUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(ai.id, uami.id, openAiUserRoleId)
  scope: ai
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', openAiUserRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource cogUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(ai.id, uami.id, cogUserRoleId)
  scope: ai
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', cogUserRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource openAiUserDeployer 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(deployerObjectId)) {
  name: guid(ai.id, deployerObjectId, openAiUserRoleId)
  scope: ai
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', openAiUserRoleId)
    principalId: deployerObjectId
    principalType: deployerPrincipalType
  }
}

resource aiDiag 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-law'
  scope: ai
  properties: {
    workspaceId: law.id
    metrics: [ { category: 'AllMetrics', enabled: true } ]
    logs: [ { categoryGroup: 'allLogs', enabled: false } ]
  }
}

output aiName string = ai.name
output openAiEndpoint string = 'https://${ai.name}.openai.azure.com/'
output contentSafetyEndpoint string = 'https://${ai.name}.cognitiveservices.azure.com/'
