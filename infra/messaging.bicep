// Stage 2 — messaging: Service Bus Standard, topic `letters` + subscription `elf-reader`,
// queues `gift-specs` and `finished-goods`. Max delivery 5, lock 2 min, dead-letter on expiry.
// Entra-only (local auth off); id-santa-factory gets Azure Service Bus Data Owner.
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

param location string = resourceGroup().location
param factoryResourceGroupName string = resourceGroup().name
param tags object = {}

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var sbDataOwnerRoleId = '090c5cfd-751d-490a-894a-3ce6f1109419'

var entitySettings = {
  maxDeliveryCount: 5
  lockDuration: 'PT2M'
  deadLetteringOnMessageExpiration: true
  defaultMessageTimeToLive: 'P1D'
}

resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: names.identity
}

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.logAnalytics
}

resource sb 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: names.serviceBus
  location: location
  tags: tags
  sku: { name: 'Standard', tier: 'Standard' }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

resource topic 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' = {
  parent: sb
  name: 'letters'
  properties: {
    defaultMessageTimeToLive: entitySettings.defaultMessageTimeToLive
    enableBatchedOperations: true
  }
}

resource elfReaderSub 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2024-01-01' = {
  parent: topic
  name: 'elf-reader'
  properties: {
    maxDeliveryCount: entitySettings.maxDeliveryCount
    lockDuration: entitySettings.lockDuration
    deadLetteringOnMessageExpiration: entitySettings.deadLetteringOnMessageExpiration
    defaultMessageTimeToLive: entitySettings.defaultMessageTimeToLive
  }
}

resource queues 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = [for q in [ 'gift-specs', 'gift-specs-priority', 'finished-goods' ]: {
  parent: sb
  name: q
  properties: {
    maxDeliveryCount: entitySettings.maxDeliveryCount
    lockDuration: entitySettings.lockDuration
    deadLetteringOnMessageExpiration: entitySettings.deadLetteringOnMessageExpiration
    defaultMessageTimeToLive: entitySettings.defaultMessageTimeToLive
  }
}]

resource sbDataOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sb.id, uami.id, sbDataOwnerRoleId)
  scope: sb
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', sbDataOwnerRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Platform metrics also land in Log Analytics (AzureMetrics) for the workbook / ad-hoc KQL.
resource sbDiag 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-law'
  scope: sb
  properties: {
    workspaceId: law.id
    metrics: [ { category: 'AllMetrics', enabled: true } ]
    logs: [ { categoryGroup: 'allLogs', enabled: true } ]
  }
}

output serviceBusName string = sb.name
output serviceBusFqdn string = '${sb.name}.servicebus.windows.net'
