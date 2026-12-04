// Stage 6 — observability (deployed to rg-santa-observability, HANDOFF §7):
// Service Group + members, health model hm-santa-factory (entities, relationships, signals, alerts),
// standard availability tests on letters-api, the North Pole workbook; optional AMW for SLIs (D1).
// Deploy only after ~24 h of traffic: dynamic thresholds need history.
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

param location string = resourceGroup().location
@description('Health model region. TODO(decision): D2 — verify health model preview availability in swedencentral, else westeurope.')
param healthModelLocation string = location
param factoryResourceGroupName string = 'rg-santa-factory'
param tags object = {}

@description('Create the tenant-scope Service Group and memberships (needs Service Group Contributor at tenant root).')
param deployServiceGroup bool = true
param serviceGroupName string = 'santa-factory'

@description('D1: SLIs via an Azure Monitor Workspace. Default off — KQL signals instead.')
param enableSli bool = false

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var factoryRg = resourceGroup(factoryResourceGroupName)
var hmApi = '2026-05-01-preview' // documentation only; Bicep needs literal api versions below

// ---------- existing workload resources ----------
resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.logAnalytics
  scope: factoryRg
}
resource appi 'Microsoft.Insights/components@2020-02-02' existing = {
  name: names.appInsights
  scope: factoryRg
}
resource cae 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: names.containerAppsEnv
  scope: factoryRg
}
resource workshopApp 'Microsoft.App/containerApps@2025-01-01' existing = {
  name: 'workshop'
  scope: factoryRg
}
resource sb 'Microsoft.ServiceBus/namespaces@2024-01-01' existing = {
  name: names.serviceBus
  scope: factoryRg
}
resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' existing = {
  name: names.postgres
  scope: factoryRg
}

// ---------- Service Group ----------
module serviceGroup 'modules/service-group.bicep' = if (deployServiceGroup) {
  name: 'sg-${serviceGroupName}'
  scope: tenant()
  params: {
    serviceGroupName: serviceGroupName
  }
}

module serviceGroupMembers 'modules/service-group-members.bicep' = if (deployServiceGroup) {
  name: 'sg-members-${serviceGroupName}'
  scope: factoryRg
  params: {
    factoryResourceGroupName: factoryResourceGroupName
    serviceGroupId: '/providers/Microsoft.Management/serviceGroups/${serviceGroupName}'
  }
  dependsOn: [ serviceGroup ]
}

// ---------- Health model ----------
// TODO(decision): verify against preview API — Microsoft.CloudHealth/healthmodels@2026-05-01-preview shapes
// (signal kinds, dimensionFilter syntax, dynamic-threshold fields, severity strings) were taken from the
// Bicep type definitions; semantics are not documented yet.
resource hm 'Microsoft.CloudHealth/healthmodels@2026-05-01-preview' = {
  name: 'hm-santa-factory'
  location: healthModelLocation
  tags: union(tags, { apiVersion: hmApi })
  identity: { type: 'SystemAssigned' }
  properties: {}
}

resource hmAuth 'Microsoft.CloudHealth/healthmodels/authenticationsettings@2026-05-01-preview' = {
  parent: hm
  name: 'system-identity'
  properties: {
    authenticationKind: 'ManagedIdentity'
    displayName: 'Health model system-assigned identity'
    managedIdentityName: 'SystemAssigned'
  }
}

// The health model reads metrics and KQL in rg-santa-factory: Monitoring Reader + Log Analytics Reader.
module hmRoles 'modules/rg-role-assignments.bicep' = {
  name: 'hm-roles'
  scope: factoryRg
  params: {
    principalId: hm.identity.principalId
    roleDefinitionIds: [
      '43d0d8ad-25c7-4714-9337-8ba259a9fe05' // Monitoring Reader
      '73c42c96-874c-492b-b04d-ab87d138a893' // Log Analytics Reader
    ]
  }
}

var auth = hmAuth.name
var lawId = law.id

// Static rules. Dynamic rules: sensitivity instead of threshold (TODO(decision): verify dynamic-threshold
// semantics of ThresholdRuleV2 — sensitivity + lookBackWindow are assumed to switch on dynamic thresholds).
var dynamicRules = {
  degradedRule: { operator: 'GreaterThan', sensitivity: 'Medium', lookBackWindow: 'P7D' }
  unhealthyRule: { operator: 'GreaterThan', sensitivity: 'Low', lookBackWindow: 'P7D' }
}

// Alerts per entity: Degraded = Sev2, Unhealthy = Sev1, no action group. Titles without spaces
// (sf-{entity}-{state}) because SRE Agent matches alert titles and they arrive URL-encoded.
// TODO(decision): verify against preview API how the generated alert rule is named — we put the
// sf-{entity}-{state} name into the description; if the rule name is derivable, use it there instead.
func entityAlerts(entity string) object => {
  degraded: { severity: 'Sev2', description: 'sf-${entity}-degraded', actionGroupIds: [] }
  unhealthy: { severity: 'Sev1', description: 'sf-${entity}-unhealthy', actionGroupIds: [] }
}

// --- KQL (workspace tables). Custom dimensions of AppMetrics are in Properties.
var kqlIntake5xx = '''
AppRequests
| where TimeGenerated > ago(10m)
| where AppRoleName in ("letters-web", "letters-api")
| summarize total = count(), failed = countif(toint(ResultCode) >= 500)
| project Value = iff(total == 0, 0.0, 100.0 * failed / total)
'''
var kqlIntakeP95 = '''
AppRequests
| where TimeGenerated > ago(10m)
| where AppRoleName == "letters-api" and Name has "/api/letters"
| summarize p95 = percentile(DurationMs, 95)
| project Value = coalesce(p95, 0.0)
'''
var kqlIntakeAvailability = '''
AppAvailabilityResults
| where TimeGenerated > ago(15m)
| where Name startswith "sf-letters-api"
| summarize total = count(), ok = countif(Success == true)
| project Value = iff(total == 0, 100.0, 100.0 * ok / total)
'''
var kqlElfDepFailure = '''
AppDependencies
| where TimeGenerated > ago(10m)
| where AppRoleName == "elf-reader" and Target has "openai.azure.com"
| summarize total = count(), failed = countif(Success == false)
| project Value = iff(total == 0, 0.0, 100.0 * failed / total)
'''
var kqlElfDepP95 = '''
AppDependencies
| where TimeGenerated > ago(10m)
| where AppRoleName == "elf-reader" and Target has "openai.azure.com"
| summarize p95 = percentile(DurationMs, 95)
| project Value = coalesce(p95, 0.0)
'''
// Backlog per replica needs the gift-specs depth in Application Insights: workshop must publish an
// observable gauge `queue_active_messages` with dimension `queue` (FactoryBus.ActiveAsync).
// TODO(decision): app gauge `queue_active_messages{queue}` is assumed; Service Bus metrics exported via
// diagnostic settings carry no EntityName dimension, so AzureMetrics cannot answer this per queue.
var kqlWorkshopBacklogPerReplica = '''
let depth = toscalar(AppMetrics
  | where TimeGenerated > ago(5m)
  | where Name == "queue_active_messages" and tostring(Properties.queue) == "gift-specs"
  | summarize max(Max));
let replicas = toscalar(AppMetrics
  | where TimeGenerated > ago(5m)
  | where AppRoleName == "workshop"
  | summarize dcount(AppRoleInstance));
print Value = iff(isempty(depth), 0.0, todouble(depth) / max_of(todouble(replicas), 1.0))
'''
var kqlWorkshop429 = '''
AppMetrics
| where TimeGenerated > ago(10m)
| where AppRoleName == "workshop" and Name == "openai_requests_total"
| summarize total = sum(Sum), throttled = sumif(Sum, tostring(Properties.status_code) == "429")
| project Value = iff(total == 0, 0.0, 100.0 * throttled / total)
'''
var kqlWorkshopBudget = '''
let used = toscalar(AppMetrics | where TimeGenerated > ago(10m) | where Name == "image_budget_used" | summarize arg_max(TimeGenerated, Max) | project Max);
let cap = toscalar(AppMetrics | where TimeGenerated > ago(10m) | where Name == "image_budget_cap" | summarize arg_max(TimeGenerated, Max) | project Max);
print Value = iff(isempty(cap) or cap == 0, 0.0, 100.0 * todouble(used) / todouble(cap))
'''
var kqlLogisticsOnTime = '''
AppMetrics
| where TimeGenerated > ago(1h)
| where Name == "gifts_delivered_total"
| summarize total = sum(Sum), onTime = sumif(Sum, tostring(Properties.on_time) =~ "true")
| project Value = iff(total == 0, 100.0, 100.0 * onTime / total)
'''
// AppMetrics stores histograms as Sum/Count/Min/Max only — no percentiles. Max per minute is the proxy.
// TODO(decision): sleigh_departure_delay p95 is approximated by percentile of per-interval Max values.
var kqlLogisticsDelay = '''
AppMetrics
| where TimeGenerated > ago(30m)
| where Name == "sleigh_departure_delay_seconds"
| summarize p95 = percentile(Max, 95)
| project Value = coalesce(p95, 0.0)
'''

resource root 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'santa-observable-factory'
  properties: {
    displayName: 'Santa Observable Factory'
    canvasPosition: { x: 400, y: 0 }
    icon: { iconName: 'SystemComponent' }
    impact: 'Standard'
    // Rollup = worst child.
    signalGroups: {
      dependencies: { aggregationType: 'WorstOf' } // TODO(decision): verify against preview API (aggregationType values)
    }
  }
}

resource intake 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'letter-intake'
  properties: {
    displayName: 'Letter Intake (letters-web, letters-api)'
    canvasPosition: { x: 0, y: 200 }
    icon: { iconName: 'SystemComponent' }
    impact: 'Standard'
    alerts: entityAlerts('letter-intake')
    signalGroups: {
      azureLogAnalytics: {
        authenticationSetting: auth
        logAnalyticsWorkspaceResourceId: lawId
        signals: [
          {
            name: 'intake-5xx-rate'
            signalKind: 'LogAnalyticsQuery'
            displayName: '5xx rate % (letters-web + letters-api)'
            queryText: kqlIntake5xx
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            // TODO(decision): HANDOFF gives no 5xx threshold — 2 % Degraded / 10 % Unhealthy chosen.
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 2 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 10 }
            }
          }
          {
            name: 'intake-p95-latency'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'p95 latency POST /api/letters (ms)'
            queryText: kqlIntakeP95
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT1M'
            dataUnit: 'MilliSeconds'
            evaluationRules: dynamicRules
          }
          {
            name: 'intake-availability'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'Availability test success % (/readyz, /api/stats)'
            queryText: kqlIntakeAvailability
            valueColumnName: 'Value'
            timeGrain: 'PT15M'
            refreshInterval: 'PT5M'
            dataUnit: 'Percent'
            // TODO(decision): HANDOFF says "imported alert rule"; the preview has no alert-rule signal kind in
            // the Bicep types, so the availability results are queried directly. 90 % / 67 % = 1 / 2 of 3 locations.
            evaluationRules: {
              degradedRule: { operator: 'LessThan', threshold: 90 }
              unhealthyRule: { operator: 'LessThan', threshold: 67 }
            }
          }
        ]
      }
    }
  }
}

resource elfReader 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'elf-reader'
  properties: {
    displayName: 'Elf Reader (elf-reader, gpt-4o-mini)'
    canvasPosition: { x: 250, y: 200 }
    icon: { iconName: 'SystemComponent' }
    impact: 'Standard'
    alerts: entityAlerts('elf-reader')
    signalGroups: {
      azureResource: {
        authenticationSetting: auth
        azureResourceId: sb.id
        signals: [
          {
            name: 'elf-reader-dlq'
            signalKind: 'AzureResourceMetric'
            displayName: 'Dead-lettered messages on topic letters (sub elf-reader)'
            metricNamespace: 'Microsoft.ServiceBus/namespaces'
            metricName: 'DeadletteredMessages'
            aggregationType: 'Maximum'
            timeGrain: 'PT5M'
            refreshInterval: 'PT1M'
            // Service Bus metrics are split by EntityName = topic, not subscription; elf-reader is the only sub.
            // TODO(decision): verify against preview API — dimensionFilter string syntax.
            dimensionFilter: 'EntityName eq \'letters\''
            dataUnit: 'Count'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 0 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 20 }
            }
          }
        ]
      }
      azureLogAnalytics: {
        authenticationSetting: auth
        logAnalyticsWorkspaceResourceId: lawId
        signals: [
          {
            name: 'elf-reader-openai-failures'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'Dependency failure % to Azure OpenAI'
            queryText: kqlElfDepFailure
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            // TODO(decision): HANDOFF gives no threshold — 5 % Degraded / 25 % Unhealthy chosen (F4 injects 30 %).
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 5 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 25 }
            }
          }
          {
            name: 'elf-reader-openai-p95'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'Dependency p95 to Azure OpenAI (ms)'
            queryText: kqlElfDepP95
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT1M'
            dataUnit: 'MilliSeconds'
            evaluationRules: dynamicRules
          }
        ]
      }
    }
  }
}

resource workshop 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'workshop'
  properties: {
    displayName: 'Workshop (workshop, gpt-image-1, Storage)'
    canvasPosition: { x: 500, y: 200 }
    icon: { iconName: 'SystemComponent' }
    impact: 'Standard'
    alerts: entityAlerts('workshop')
    signalGroups: {
      azureResource: {
        authenticationSetting: auth
        azureResourceId: workshopApp.id
        signals: [
          {
            name: 'workshop-restarts'
            signalKind: 'AzureResourceMetric'
            displayName: 'Container restarts'
            metricNamespace: 'Microsoft.App/containerApps'
            metricName: 'RestartCount'
            aggregationType: 'Total'
            // TODO(decision): HANDOFF says > 3 per 10 min; PT10M is not an Azure Monitor metric grain, PT15M used.
            timeGrain: 'PT15M'
            refreshInterval: 'PT1M'
            dataUnit: 'Count'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 1 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 3 }
            }
          }
        ]
      }
      azureLogAnalytics: {
        authenticationSetting: auth
        logAnalyticsWorkspaceResourceId: lawId
        signals: [
          {
            name: 'workshop-backlog-per-replica'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'gift-specs active messages per replica'
            queryText: kqlWorkshopBacklogPerReplica
            valueColumnName: 'Value'
            timeGrain: 'PT5M'
            refreshInterval: 'PT1M'
            dataUnit: 'Count'
            // TODO(decision): HANDOFF gives Degraded > 100 only; Unhealthy > 400 chosen.
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 100 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 400 }
            }
          }
          {
            name: 'workshop-openai-429-ratio'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'gpt-image-1 429 ratio %'
            queryText: kqlWorkshop429
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            // TODO(decision): HANDOFF gives Degraded > 20 % only; Unhealthy > 50 % chosen.
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 20 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 50 }
            }
          }
          {
            name: 'workshop-image-budget'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'Image budget used / cap %'
            queryText: kqlWorkshopBudget
            valueColumnName: 'Value'
            timeGrain: 'PT10M'
            refreshInterval: 'PT5M'
            dataUnit: 'Percent'
            // TODO(decision): HANDOFF gives no threshold — 80 % Degraded / 100 % Unhealthy chosen (F5 hits 100 %).
            evaluationRules: {
              degradedRule: { operator: 'GreaterThanOrEqual', threshold: 80 }
              unhealthyRule: { operator: 'GreaterThanOrEqual', threshold: 100 }
            }
          }
        ]
      }
    }
  }
}

resource logistics 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'logistics'
  properties: {
    displayName: 'Logistics (logistics, Postgres)'
    canvasPosition: { x: 750, y: 200 }
    icon: { iconName: 'SystemComponent' }
    impact: 'Standard'
    alerts: entityAlerts('logistics')
    signalGroups: {
      dependencies: { aggregationType: 'WorstOf' } // finished-goods child below
      azureResource: {
        authenticationSetting: auth
        azureResourceId: pg.id
        signals: [
          {
            name: 'postgres-failed-connections'
            signalKind: 'AzureResourceMetric'
            displayName: 'Postgres failed connections'
            metricNamespace: 'Microsoft.DBforPostgreSQL/flexibleServers'
            metricName: 'connections_failed'
            aggregationType: 'Total'
            timeGrain: 'PT5M'
            refreshInterval: 'PT1M'
            dataUnit: 'Count'
            // TODO(decision): HANDOFF gives no threshold — > 0 Degraded / > 10 Unhealthy chosen (F6).
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 0 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 10 }
            }
          }
        ]
      }
      azureLogAnalytics: {
        authenticationSetting: auth
        logAnalyticsWorkspaceResourceId: lawId
        signals: [
          {
            name: 'logistics-on-time-ratio'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'On-time deliveries % (1 h)'
            queryText: kqlLogisticsOnTime
            valueColumnName: 'Value'
            timeGrain: 'PT1H'
            refreshInterval: 'PT5M'
            dataUnit: 'Percent'
            evaluationRules: {
              degradedRule: { operator: 'LessThan', threshold: 95 }
              unhealthyRule: { operator: 'LessThan', threshold: 90 }
            }
          }
          {
            name: 'logistics-departure-delay-p95'
            signalKind: 'LogAnalyticsQuery'
            displayName: 'Sleigh departure delay p95 (s)'
            queryText: kqlLogisticsDelay
            valueColumnName: 'Value'
            timeGrain: 'PT30M'
            refreshInterval: 'PT5M'
            dataUnit: 'Seconds'
            evaluationRules: dynamicRules
          }
        ]
      }
    }
  }
}

resource finishedGoods 'Microsoft.CloudHealth/healthmodels/entities@2026-05-01-preview' = {
  parent: hm
  name: 'finished-goods'
  properties: {
    displayName: 'finished-goods queue'
    canvasPosition: { x: 750, y: 400 }
    icon: { iconName: 'Resource' }
    impact: 'Standard'
    signalGroups: {
      azureResource: {
        authenticationSetting: auth
        azureResourceId: sb.id
        signals: [
          {
            name: 'finished-goods-depth'
            signalKind: 'AzureResourceMetric'
            displayName: 'finished-goods active messages'
            metricNamespace: 'Microsoft.ServiceBus/namespaces'
            metricName: 'ActiveMessages'
            aggregationType: 'Maximum'
            timeGrain: 'PT5M'
            refreshInterval: 'PT1M'
            dimensionFilter: 'EntityName eq \'finished-goods\'' // TODO(decision): verify against preview API
            dataUnit: 'Count'
            // TODO(decision): HANDOFF lists both static 200/1000 and "queue depth uses dynamic thresholds";
            // static used so the numbers in the spec hold on day one (no history needed).
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 200 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 1000 }
            }
          }
        ]
      }
    }
  }
}

var relationships = [
  { parent: root.name, child: intake.name }
  { parent: root.name, child: elfReader.name }
  { parent: root.name, child: workshop.name }
  { parent: root.name, child: logistics.name }
  { parent: logistics.name, child: finishedGoods.name }
]

resource rels 'Microsoft.CloudHealth/healthmodels/relationships@2026-05-01-preview' = [for r in relationships: {
  parent: hm
  name: '${r.parent}--${r.child}'
  properties: {
    parentEntityName: r.parent
    childEntityName: r.child
  }
}]

// ---------- Availability tests on letters-api ----------
var lettersApiHost = 'letters-api.${cae.properties.defaultDomain}'
var webTests = [
  { name: 'sf-letters-api-readyz', path: '/readyz' }
  { name: 'sf-letters-api-stats', path: '/api/stats' }
]
var webTestLocations = [
  { Id: 'emea-se-sto-edge' } // Sweden Central
  { Id: 'emea-nl-ams-azr' } // West Europe
  { Id: 'emea-fr-pra-edge' } // France Central
]

resource tests 'Microsoft.Insights/webtests@2022-06-15' = [for t in webTests: {
  name: t.name
  location: location
  tags: union(tags, { 'hidden-link:${appi.id}': 'Resource' })
  kind: 'standard'
  properties: {
    SyntheticMonitorId: t.name
    Name: t.name
    Kind: 'standard'
    Enabled: true
    Frequency: 300
    Timeout: 30
    RetryEnabled: true
    Locations: webTestLocations
    Request: {
      RequestUrl: 'https://${lettersApiHost}${t.path}'
      HttpVerb: 'GET'
      ParseDependentRequests: false
    }
    ValidationRules: {
      ExpectedHttpStatusCode: 200
      SSLCheck: true
      SSLCertRemainingLifetimeCheck: 7
    }
  }
}]

// Sev2, no action group. Name is the alert title SRE Agent sees.
resource testAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for (t, i) in webTests: {
  name: t.name
  location: 'global'
  tags: tags
  properties: {
    description: 'Availability test ${t.name} failing from 2 of 3 locations.'
    severity: 2
    enabled: true
    scopes: [ tests[i].id, appi.id ]
    evaluationFrequency: 'PT1M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.WebtestLocationAvailabilityCriteria'
      webTestId: tests[i].id
      componentId: appi.id
      failedLocationCount: 2
    }
    actions: []
  }
}]

// ---------- Workbook ----------
resource workbook 'Microsoft.Insights/workbooks@2023-06-01' = {
  name: guid(resourceGroup().id, 'north-pole-workbook')
  location: location
  tags: tags
  kind: 'shared'
  properties: {
    displayName: 'North Pole — Santa Observable Factory'
    category: 'workbook'
    sourceId: toLower(appi.id)
    serializedData: loadTextContent('../workbook/north-pole.json')
    version: '1.0'
  }
}

// ---------- D1: SLIs (off by default) ----------
resource amw 'Microsoft.Monitor/accounts@2023-04-03' = if (enableSli) {
  name: 'amw-santa-factory'
  location: location
  tags: tags
}
// TODO(decision): D1 — SLI resources (gift-on-time 95 %/1 d, letters-availability 99.5 %, sleigh-punctuality 98 %)
// need metrics in the AMW (OTel Collector sidecar, infra/modules/otel-collector.bicep) and the SLI preview API;
// not modelled until D1 flips to yes. The same measures exist above as KQL signals.

output healthModelId string = hm.id
output workbookId string = workbook.id
output availabilityTestIds array = [for (t, i) in webTests: tests[i].id]
output amwId string = enableSli ? amw.id : ''
