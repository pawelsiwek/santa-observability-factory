// Stage 7 — Azure SRE Agent (HANDOFF §7). Deployed to rg-santa-observability; manages rg-santa-factory.
// Incident source: Azure Monitor alerts (the health model + availability alerts). Review mode: the agent
// proposes, a human approves. Roles: Monitoring Contributor (subscription), Contributor (rg-santa-factory),
// Cognitive Services Contributor (rg-santa-factory — F1 fix raises deployment capacity).
// The incident connection itself may still need one click in the portal (HANDOFF §12.1 allows it).
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

@description('TODO(decision): D2 — verify SRE Agent availability in swedencentral (else eastus2 / australiaeast).')
param agentLocation string = resourceGroup().location
param factoryResourceGroupName string = 'rg-santa-factory'
param agentName string = 'sre-santa-factory'
param tags object = {}

@allowed([ 'Review', 'Autonomous', 'ReadOnly' ])
@description('Default action mode. HANDOFF §7: Sev1–Sev2 in Review; autonomous only for the scale-rule/capacity class.')
param actionMode string = 'Review'

@allowed([ 'Low', 'High' ])
param accessLevel string = 'High'

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var factoryRg = resourceGroup(factoryResourceGroupName)

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.logAnalytics
  scope: factoryRg
}

resource agentIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-santa-sre-agent'
  location: agentLocation
  tags: tags
}

// The agent's own telemetry, kept apart from the factory's App Insights (same workspace).
resource agentAppi 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-santa-sre-agent'
  location: agentLocation
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: law.id
    IngestionMode: 'LogAnalytics'
  }
}

module subRoles 'modules/sub-role-assignments.bicep' = {
  name: 'sre-agent-sub-roles'
  scope: subscription()
  params: {
    principalId: agentIdentity.properties.principalId
    roleDefinitionIds: [
      '749f88d5-cbae-40b8-bcfc-e573ddc772fa' // Monitoring Contributor
    ]
  }
}

module factoryRoles 'modules/rg-role-assignments.bicep' = {
  name: 'sre-agent-factory-roles'
  scope: factoryRg
  params: {
    principalId: agentIdentity.properties.principalId
    roleDefinitionIds: [
      'b24988ac-6180-42a0-ab88-20f7382dd24c' // Contributor
      '25fbc0a9-bd7c-42a3-aa1a-3b75d497ee68' // Cognitive Services Contributor
    ]
  }
}

module observabilityRoles 'modules/rg-role-assignments.bicep' = {
  name: 'sre-agent-observability-roles'
  params: {
    principalId: agentIdentity.properties.principalId
    roleDefinitionIds: [
      'acdd72a7-3385-48ef-bd42-f606fba81ae7' // Reader (health model, alerts, workbook)
    ]
  }
}

// Shapes from the Bicep type definitions for Microsoft.App/agents@2026-01-01.
// TODO(decision): verify against API — identity type string, accessLevel/mode values and the
// incidentManagementConfiguration fields (connectionName) are not validated by the type definitions.
// TODO(decision): the per-severity response plan (Sev1–Sev2 Review, autonomous for scale/capacity) is not
// in the resource schema — configure it in the SRE Agent portal after deployment.
resource agent 'Microsoft.App/agents@2026-01-01' = {
  name: agentName
  location: agentLocation
  tags: tags
  identity: {
    type: 'SystemAssigned, UserAssigned'
    userAssignedIdentities: { '${agentIdentity.id}': {} }
  }
  properties: {
    knowledgeGraphConfiguration: {
      identity: agentIdentity.id
      managedResources: [ subscriptionResourceId('Microsoft.Resources/resourceGroups', factoryResourceGroupName) ]
    }
    actionConfiguration: {
      accessLevel: accessLevel
      identity: agentIdentity.id
      mode: actionMode
    }
    logConfiguration: {
      applicationInsightsConfiguration: {
        appId: agentAppi.properties.AppId
        connectionString: agentAppi.properties.ConnectionString
      }
    }
    incidentManagementConfiguration: {
      type: 'AzMonitor'
      connectionName: 'azmonitor'
    }
  }
  dependsOn: [ subRoles, factoryRoles, observabilityRoles ]
}

output agentId string = agent.id
output agentIdentityPrincipalId string = agentIdentity.properties.principalId
