// Service Group `santa-factory` (tenant scope, preview). Needs Service Group Contributor at the root
// service group (= tenant id) for the deployer.
// TODO(decision): verify against preview API — Microsoft.Management/serviceGroups api-version and the parent shape.
targetScope = 'tenant'

param serviceGroupName string = 'santa-factory'
param displayName string = 'Santa Observable Factory'

resource sg 'Microsoft.Management/serviceGroups@2024-02-01-preview' = {
  name: serviceGroupName
  properties: {
    displayName: displayName
    parent: {
      resourceId: '/providers/Microsoft.Management/serviceGroups/${tenant().tenantId}'
    }
  }
}

output serviceGroupId string = sg.id
