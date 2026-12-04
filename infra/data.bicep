// Stage 3 — data: PostgreSQL Flexible Server B1ms (Entra-only auth) with database `factory`,
// firewall rule `allow-container-apps`; Storage account with containers `gifts` (public blob)
// and `letters-synthetic` (private). Network default action Allow — chaos F3 flips it to Deny.
//
// The Postgres role for id-santa-factory cannot be created from ARM: tools/deploy.ps1 runs
// pgaadauth_create_principal with the deployer's Entra token right after this stage.
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

param location string = resourceGroup().location
param factoryResourceGroupName string = resourceGroup().name
param tags object = {}

@description('Object id of the deployer (user or service principal). Becomes Postgres Entra admin and gets Storage Blob Data Contributor (image pool upload).')
param deployerObjectId string

@description('UPN (user) or display name (service principal) of the deployer — the Postgres Entra admin login name.')
param deployerPrincipalName string

@allowed([ 'User', 'ServicePrincipal', 'Group' ])
param deployerPrincipalType string = 'User'

@description('PostgreSQL major version.')
param postgresVersion string = '16'

@description('Compute SKU. B1ms is the cheapest; when a region reports RegionalAllocationFailed try Standard_B2s or Standard_D2ds_v4.')
param postgresSkuName string = 'Standard_B1ms'

@allowed([ 'Burstable', 'GeneralPurpose', 'MemoryOptimized' ])
param postgresSkuTier string = 'Burstable'

@description('Region for the Postgres server only (storage stays in location). Use when the main region has no capacity.')
param postgresLocation string = location

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var blobContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: names.identity
}

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.logAnalytics
}

// ---------- PostgreSQL ----------
resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: names.postgres
  location: postgresLocation
  tags: tags
  sku: { name: postgresSkuName, tier: postgresSkuTier }
  properties: {
    version: postgresVersion
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    network: { publicNetworkAccess: 'Enabled' }
    // Entra only: no admin password exists anywhere. B1ms default max_connections = 50 (F6 relies on it).
    // TODO(decision): HANDOFF allows password auth for the admin; disabled here so no secret is needed.
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
  }
}

resource pgAdmin 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: pg
  name: deployerObjectId
  properties: {
    principalType: deployerPrincipalType
    principalName: deployerPrincipalName
    tenantId: tenant().tenantId
  }
}

resource pgDb 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: pg
  name: names.postgresDb
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
  dependsOn: [ pgAdmin ]
}

// 0.0.0.0 = "Allow public access from any Azure service" (Container Apps consumption has no fixed egress IP).
resource pgFirewall 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: pg
  name: 'allow-container-apps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
  dependsOn: [ pgDb ]
}

resource pgDiag 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-law'
  scope: pg
  properties: {
    workspaceId: law.id
    metrics: [ { category: 'AllMetrics', enabled: true } ]
    logs: [ { categoryGroup: 'allLogs', enabled: false } ]
  }
}

// ---------- Storage ----------
resource st 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: names.storage
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: true // gifts/{id}.png is read anonymously by browsers
    allowSharedKeyAccess: false // Entra only; uploads use id-santa-factory / az --auth-mode login
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    publicNetworkAccess: 'Enabled'
    networkAcls: {
      defaultAction: 'Allow' // F3 sets Deny without any rule for Container Apps
      bypass: 'AzureServices'
      ipRules: []
      virtualNetworkRules: []
    }
  }
}

resource blobSvc 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: st
  name: 'default'
  properties: {
    cors: {
      corsRules: []
    }
  }
}

resource giftsContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobSvc
  name: 'gifts'
  properties: { publicAccess: 'Blob' } // blobs readable, listing off
}

resource syntheticContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobSvc
  name: 'letters-synthetic'
  properties: { publicAccess: 'None' }
}

resource stBlobUami 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(st.id, uami.id, blobContributorRoleId)
  scope: st
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobContributorRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource stBlobDeployer 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(st.id, deployerObjectId, blobContributorRoleId)
  scope: st
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobContributorRoleId)
    principalId: deployerObjectId
    principalType: deployerPrincipalType
  }
}

resource blobDiag 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-law'
  scope: blobSvc
  properties: {
    workspaceId: law.id
    metrics: [ { category: 'Transaction', enabled: true } ]
    logs: [
      { category: 'StorageWrite', enabled: true } // F3: 403 AuthorizationFailure / network rule evidence
    ]
  }
}

output postgresName string = pg.name
output postgresHost string = pg.properties.fullyQualifiedDomainName
output storageName string = st.name
output blobEndpoint string = 'https://${st.name}.blob.${environment().suffixes.storage}'
