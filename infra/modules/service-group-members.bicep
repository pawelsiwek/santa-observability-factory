// Service Group membership for the workload resources (deployed into rg-santa-factory).
// Membership is an extension resource on each member: Microsoft.Relationships/serviceGroupMember.
// TODO(decision): verify against preview API — resource name convention and properties.targetId.
targetScope = 'resourceGroup'

import { factoryNames, services } from 'naming.bicep'

param factoryResourceGroupName string = resourceGroup().name
param serviceGroupId string

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
// Name pattern is [a-zA-Z0-9]{3,64}. TODO(decision): verify against preview API whether the name must be unique per target or tied to the group.
var memberName = 'santafactorymember'

resource cae 'Microsoft.App/managedEnvironments@2025-01-01' existing = { name: names.containerAppsEnv }
resource apps 'Microsoft.App/containerApps@2025-01-01' existing = [for s in services: { name: s }]
resource sb 'Microsoft.ServiceBus/namespaces@2024-01-01' existing = { name: names.serviceBus }
resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' existing = { name: names.postgres }
resource st 'Microsoft.Storage/storageAccounts@2023-05-01' existing = { name: names.storage }
resource ai 'Microsoft.CognitiveServices/accounts@2025-06-01' existing = { name: names.ai }
resource appi 'Microsoft.Insights/components@2020-02-02' existing = { name: names.appInsights }

resource caeMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: cae
  properties: { targetId: serviceGroupId }
}

resource appMembers 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = [for (s, i) in services: {
  name: memberName
  scope: apps[i]
  properties: { targetId: serviceGroupId }
}]

resource sbMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: sb
  properties: { targetId: serviceGroupId }
}

resource pgMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: pg
  properties: { targetId: serviceGroupId }
}

resource stMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: st
  properties: { targetId: serviceGroupId }
}

resource aiMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: ai
  properties: { targetId: serviceGroupId }
}

resource appiMember 'Microsoft.Relationships/serviceGroupMember@2023-09-01-preview' = {
  name: memberName
  scope: appi
  properties: { targetId: serviceGroupId }
}
