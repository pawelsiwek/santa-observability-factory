// Role assignments for a principal on the subscription.
targetScope = 'subscription'

param principalId string
@allowed([ 'User', 'ServicePrincipal', 'Group' ])
param principalType string = 'ServicePrincipal'
param roleDefinitionIds array

resource ra 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for r in roleDefinitionIds: {
  name: guid(subscription().id, principalId, r)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', r)
    principalId: principalId
    principalType: principalType
  }
}]
