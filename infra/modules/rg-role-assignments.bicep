// Role assignments for a principal on the resource group this module is deployed to.
targetScope = 'resourceGroup'

param principalId string
@allowed([ 'User', 'ServicePrincipal', 'Group' ])
param principalType string = 'ServicePrincipal'
@description('Built-in role definition GUIDs.')
param roleDefinitionIds array

resource ra 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for r in roleDefinitionIds: {
  name: guid(resourceGroup().id, principalId, r)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', r)
    principalId: principalId
    principalType: principalType
  }
}]
