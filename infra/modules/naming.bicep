// Shared naming convention. Every stage file computes names the same way so later stages can
// reference earlier resources with `existing` and each stage can be deployed on its own.
// suffix = uniqueString(subscription().id, '<factory resource group name>').

@export()
@description('Fixed service names. Service name = Container App name = image name = OTel service.name = health model entity name.')
var services = [
  'letters-web'
  'letters-api'
  'elf-reader'
  'workshop'
  'logistics'
  'elf-writer'
]

@export()
func factoryNames(suffix string) object => {
  logAnalytics: 'law-santa-factory'
  appInsights: 'appi-santa-factory'
  containerAppsEnv: 'cae-santa-factory'
  acr: 'acrsanta${suffix}'
  identity: 'id-santa-factory'
  serviceBus: 'sb-santa-${suffix}'
  postgres: 'psql-santa-${suffix}'
  postgresDb: 'factory'
  storage: 'stsanta${suffix}'
  ai: 'ai-santa-${suffix}'
  aiProject: 'proj-santa-factory'
  chatDeployment: 'elf-chat'
  imageDeployment: 'elf-paint'
  imageDeploymentMai: 'elf-paint-mai'
}
