// Stage `alerts`: metric alert rules for the factory, following Azure Monitor Baseline Alerts (AMBA,
// https://azure.github.io/azure-monitor-baseline-alerts — services/<RP>/<type>/alerts.yaml).
// They are what the Azure Copilot Observability Agent correlates into Azure Monitor issues.
// Deployed into the observability resource group; every rule targets a resource in the factory group.
//
// AMBA values are kept unless they cannot fire (or always fire) on this workload's sizes; those are
// marked TODO(decision) with the AMBA value next to them.
//
// Also from AMBA (services/Resources/subscriptions, the ALZ pattern): Service Health and Resource Health activity
// log alerts, delete alerts for Storage and Application Insights, and notifications through ONE action group attached
// by an alert processing rule (not per rule). The processing rule matches the "[santa-factory]" prefix every rule here
// carries in its description, like AMBA's includePatternAlertsOnly, so other alerts in the subscription are untouched.
//
// Deployed with Bicep, not with the AMBA Azure Policy initiative: one workload in one subscription, resources fixed.
//
//   tools/deploy.sh -s alerts [--alert-email you@example.com]
targetScope = 'resourceGroup'

import { factoryNames, services } from 'modules/naming.bicep'

param factoryResourceGroupName string
param tags object = {}
@description('Optional e-mail receivers of the action group that the alert processing rule attaches to every rule here. Empty = no notifications (alerts still fire and the Observability Agent still sees them).')
param alertEmails array = []
@description('Severities that are e-mailed. All severities still fire (and reach the Observability Agent); only these notify.')
param notifySeverities array = [ 'Sev0', 'Sev1' ]

var suffix = uniqueString(subscription().id, factoryResourceGroupName)
var names = factoryNames(suffix)
var factoryRg = resourceGroup(factoryResourceGroupName)
var factoryRgId = '${subscription().id}/resourceGroups/${factoryResourceGroupName}'

resource sb 'Microsoft.ServiceBus/namespaces@2024-01-01' existing = {
  name: names.serviceBus
  scope: factoryRg
}
resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' existing = {
  name: names.postgres
  scope: factoryRg
}
resource st 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: names.storage
  scope: factoryRg
}
resource ai 'Microsoft.CognitiveServices/accounts@2024-10-01' existing = {
  name: names.ai
  scope: factoryRg
}
resource appi 'Microsoft.Insights/components@2020-02-02' existing = {
  name: names.appInsights
  scope: factoryRg
}

resource ag 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmails)) {
  name: 'ag-santa-factory'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'santa'
    enabled: true
    emailReceivers: [for (e, i) in alertEmails: { name: 'email-${i}', emailAddress: e, useCommonAlertSchema: true }]
  }
}
var prefix = '[santa-factory]'

// AMBA ALZ: one action group, attached by an alert processing rule instead of per rule.
resource apr 'Microsoft.AlertsManagement/actionRules@2021-08-08' = if (!empty(alertEmails)) {
  name: 'apr-santa-factory'
  location: 'global'
  tags: tags
  properties: {
    description: 'Sends ${prefix} alerts of ${join(notifySeverities, ', ')} to ag-santa-factory'
    enabled: true
    scopes: [ subscription().id ]
    conditions: [
      { field: 'Description', operator: 'Contains', values: [ prefix ] }
      { field: 'Severity', operator: 'Equals', values: notifySeverities }
    ]
    actions: [ { actionType: 'AddActionGroups', actionGroupIds: [ ag.id ] } ]
  }
}

// ---------- rule definitions ----------
// op: GreaterThan | GreaterThanOrEqual | LessThan | LessThanOrEqual; agg: Average | Maximum | Minimum | Total | Count
// dims: optional dimension filters (splits the rule into one time series per value).

// AMBA services/App/containerApps — per app.
var containerAppRules = [
  // TODO(decision): AMBA 900000000 (0.9 core); every app here has 0.25 vCPU, so 90 % of that.
  { key: 'cpu', metric: 'UsageNanoCores', op: 'GreaterThan', threshold: 225000000, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', desc: 'CPU above 90 % of the 0.25 vCPU limit' }
  // AMBA 500000000 — ~93 % of the 0.5 Gi limit; F2's OOM revision crosses it before being killed.
  { key: 'memory', metric: 'WorkingSetBytes', op: 'GreaterThan', threshold: 500000000, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', desc: 'Working set near the 0.5 Gi limit' }
  { key: 'restarts', metric: 'RestartCount', op: 'GreaterThan', threshold: 3, agg: 'Maximum', sev: 2, win: 'PT5M', freq: 'PT1M', desc: 'Container restarts (crash / OOM loop)' }
  // Every app has minReplicas 1, so 0 replicas is always an outage.
  { key: 'replicas', metric: 'Replicas', op: 'LessThan', threshold: 1, agg: 'Maximum', sev: 1, win: 'PT5M', freq: 'PT1M', desc: 'No running replica' }
]

var otherRules = [
  // ---- AMBA services/ServiceBus/namespaces ----
  // TODO(decision): AMBA has no dimension; split per queue/topic so the alert names the stuck entity (gift-specs vs letters).
  { key: 'sb-active-messages', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'ActiveMessages', op: 'GreaterThan', threshold: 100, agg: 'Average', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [ { name: 'EntityName', operator: 'Include', values: [ '*' ] } ], desc: 'Backlog above 100 messages' }
  { key: 'sb-deadlettered', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'DeadletteredMessages', op: 'GreaterThan', threshold: 0, agg: 'Average', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [ { name: 'EntityName', operator: 'Include', values: [ '*' ] } ], desc: 'Messages in a dead-letter queue (5 failed deliveries)' }
  { key: 'sb-throttled', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'ThrottledRequests', op: 'GreaterThan', threshold: 10, agg: 'Total', sev: 0, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Service Bus throttling requests' }
  { key: 'sb-server-errors', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'ServerErrors', op: 'GreaterThan', threshold: 0, agg: 'Total', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Service Bus server errors' }
  // TODO(decision): AMBA UserErrors > 0 — lock-lost / abandon during retries counts as user error and the
  // workers retry by design; raised to 10 per 5 min so it means "something is wrong", not "a retry happened".
  { key: 'sb-user-errors', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'UserErrors', op: 'GreaterThan', threshold: 10, agg: 'Total', sev: 3, win: 'PT5M', freq: 'PT5M', dims: [], desc: 'Service Bus user errors' }
  { key: 'sb-abandoned', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'AbandonMessage', op: 'GreaterThan', threshold: 1, agg: 'Total', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Messages abandoned (handler failures)' }
  { key: 'sb-send-latency', ns: 'Microsoft.ServiceBus/namespaces', target: sb.id, metric: 'ServerSendLatency', op: 'GreaterThan', threshold: 500, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Send latency above 500 ms' }

  // ---- AMBA services/DBforPostgreSQL/flexibleServers ----
  { key: 'pg-cpu', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'cpu_percent', op: 'GreaterThan', threshold: 90, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Postgres CPU above 90 %' }
  { key: 'pg-memory', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'memory_percent', op: 'GreaterThan', threshold: 90, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Postgres memory above 90 %' }
  { key: 'pg-storage', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'storage_percent', op: 'GreaterThan', threshold: 90, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Postgres storage above 90 %' }
  // TODO(decision): AMBA 120; B1ms has max_connections 50, so 120 can never fire — 80 % of 50.
  { key: 'pg-connections', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'active_connections', op: 'GreaterThan', threshold: 40, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Active connections above 80 % of max_connections (50 on B1ms)' }
  { key: 'pg-connections-failed', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'connections_failed', op: 'GreaterThan', threshold: 5, agg: 'Total', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Failed connections (pool exhaustion, auth)' }
  { key: 'pg-alive', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'is_db_alive', op: 'LessThan', threshold: 1, agg: 'Maximum', sev: 1, win: 'PT15M', freq: 'PT15M', dims: [], desc: 'Postgres server down' }
  { key: 'pg-deadlocks', ns: 'Microsoft.DBforPostgreSQL/flexibleServers', target: pg.id, metric: 'deadlocks', op: 'GreaterThan', threshold: 1, agg: 'Total', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Deadlocks' }

  // ---- AMBA services/Storage/storageAccounts (account + blobServices) ----
  // TODO(decision): AMBA < 100 % over 1 min; at this traffic one failed request (e.g. a 404 on a missing gift) drops a
  // minute below 100 % and the alert flaps all day. < 99 % over 15 min still catches F3's 403s.
  { key: 'st-availability', ns: 'Microsoft.Storage/storageAccounts', target: st.id, metric: 'Availability', op: 'LessThan', threshold: 99, agg: 'Average', sev: 1, win: 'PT15M', freq: 'PT5M', dims: [], desc: 'Storage availability below 99 % over 15 min' }
  { key: 'st-blob-server-latency', ns: 'Microsoft.Storage/storageAccounts/blobServices', target: '${st.id}/blobServices/default', metric: 'SuccessServerLatency', op: 'GreaterThan', threshold: 1000, agg: 'Average', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Blob server latency above 1 s' }
  { key: 'st-blob-e2e-latency', ns: 'Microsoft.Storage/storageAccounts/blobServices', target: '${st.id}/blobServices/default', metric: 'SuccessE2ELatency', op: 'GreaterThan', threshold: 1000, agg: 'Average', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'Blob end-to-end latency above 1 s' }

  // ---- AMBA services/CognitiveServices/accounts (Azure OpenAI / AI Services) ----
  { key: 'ai-total-errors', ns: 'Microsoft.CognitiveServices/accounts', target: ai.id, metric: 'TotalErrors', op: 'GreaterThan', threshold: 5, agg: 'Total', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'AI Services errors' }
  // 429 (quota, F1) and content-filter 400s land here.
  { key: 'ai-client-errors', ns: 'Microsoft.CognitiveServices/accounts', target: ai.id, metric: 'ClientErrors', op: 'GreaterThan', threshold: 0, agg: 'Total', sev: 1, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'AI Services client errors (429 throttling, 400)' }
  { key: 'ai-server-errors', ns: 'Microsoft.CognitiveServices/accounts', target: ai.id, metric: 'ServerErrors', op: 'GreaterThan', threshold: 0, agg: 'Total', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'AI Services server errors' }
  { key: 'ai-success-rate', ns: 'Microsoft.CognitiveServices/accounts', target: ai.id, metric: 'SuccessRate', op: 'LessThan', threshold: json('99.9'), agg: 'Average', sev: 3, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'AI Services success rate below 99.9 %' }
  { key: 'ai-blocked-calls', ns: 'Microsoft.CognitiveServices/accounts', target: ai.id, metric: 'BlockedCalls', op: 'GreaterThan', threshold: 0, agg: 'Total', sev: 2, win: 'PT5M', freq: 'PT1M', dims: [], desc: 'AI Services blocked calls (rate / quota)' }
  // AMBA Latency > 90 ms and AzureOpenAITimeToResponse > 200 ms are left out on purpose: chat completions take
  // seconds and image generation tens of seconds, so both would fire permanently.
  // TODO(decision): add a dynamic-threshold rule on AzureOpenAITimeToResponse once there is a week of history.
]

// Not AMBA (AMBA has no App Insights metric alerts): the agent's scope is the Application Insights
// resource, so give it application-level symptoms too. Dynamic thresholds learn the normal error rate.
var appiRules = [
  { key: 'appi-failed-requests', metric: 'requests/failed', sev: 2, desc: 'Failed requests above normal (letters-web, letters-api)' }
  { key: 'appi-failed-dependencies', metric: 'dependencies/failed', sev: 2, desc: 'Failed dependency calls above normal (OpenAI, Service Bus, Postgres, Blob)' }
  { key: 'appi-exceptions', metric: 'exceptions/count', sev: 3, desc: 'Exceptions above normal' }
]

// ---------- rules ----------
var caRuleCount = length(containerAppRules)

resource caAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for i in range(0, length(services) * caRuleCount): {
  name: 'sf-${services[i / caRuleCount]}-${containerAppRules[i % caRuleCount].key}'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix}[AMBA] ${services[i / caRuleCount]}: ${containerAppRules[i % caRuleCount].desc}'
    severity: containerAppRules[i % caRuleCount].sev
    enabled: true
    scopes: [ resourceId(subscription().subscriptionId, factoryResourceGroupName, 'Microsoft.App/containerApps', services[i / caRuleCount]) ]
    evaluationFrequency: containerAppRules[i % caRuleCount].freq
    windowSize: containerAppRules[i % caRuleCount].win
    autoMitigate: true
    targetResourceType: 'Microsoft.App/containerApps'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: containerAppRules[i % caRuleCount].key
          metricNamespace: 'Microsoft.App/containerApps'
          metricName: containerAppRules[i % caRuleCount].metric
          operator: containerAppRules[i % caRuleCount].op
          threshold: containerAppRules[i % caRuleCount].threshold
          timeAggregation: containerAppRules[i % caRuleCount].agg
        }
      ]
    }
  }
}]

resource otherAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for r in otherRules: {
  name: 'sf-${r.key}'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix}[AMBA] ${r.desc}'
    severity: r.sev
    enabled: true
    scopes: [ r.target ]
    evaluationFrequency: r.freq
    windowSize: r.win
    autoMitigate: true
    targetResourceType: r.ns
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: r.key
          metricNamespace: r.ns
          metricName: r.metric
          operator: r.op
          threshold: r.threshold
          timeAggregation: r.agg
          dimensions: r.dims
        }
      ]
    }
  }
}]

resource appiAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for r in appiRules: {
  name: 'sf-${r.key}'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix} ${r.desc}'
    severity: r.sev
    enabled: true
    scopes: [ appi.id ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    autoMitigate: true
    targetResourceType: 'microsoft.insights/components'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.MultipleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'DynamicThresholdCriterion'
          name: r.key
          metricNamespace: 'microsoft.insights/components'
          metricName: r.metric
          operator: 'GreaterThan'
          alertSensitivity: 'Medium'
          failingPeriods: { numberOfEvaluationPeriods: 4, minFailingPeriodsToAlert: 3 }
          timeAggregation: 'Count'
        }
      ]
    }
  }
}]

// ---------- activity log alerts (AMBA services/Resources/subscriptions + delete alerts) ----------
// Activity log alerts carry no severity (they show as Sev4), so the severity-filtered processing rule would drop them.
// They are rare and always worth an e-mail: the action group is attached to them directly.
var healthActions = empty(alertEmails) ? [] : [ { actionGroupId: ag.id } ]
var serviceHealthTypes = [ 'Incident', 'Maintenance', 'Security', 'ActionRequired' ]

resource serviceHealth 'Microsoft.Insights/activityLogAlerts@2020-10-01' = [for t in serviceHealthTypes: {
  name: 'sf-service-health-${toLower(t)}'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix}[AMBA] Service Health ${t} in this subscription'
    enabled: true
    scopes: [ subscription().id ]
    condition: {
      allOf: [
        { field: 'category', equals: 'ServiceHealth' }
        { field: 'properties.incidentType', equals: t }
      ]
    }
    actions: { actionGroups: healthActions }
  }
}]

// TODO(decision): AMBA scopes Resource Health to the whole subscription; here only the factory resource group.
resource resourceHealth 'Microsoft.Insights/activityLogAlerts@2020-10-01' = {
  name: 'sf-resource-health-unhealthy'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix}[AMBA] A factory resource is Degraded or Unavailable (Resource Health)'
    enabled: true
    scopes: [ factoryRgId ]
    condition: {
      allOf: [
        { field: 'category', equals: 'ResourceHealth' }
        {
          anyOf: [
            { field: 'properties.cause', equals: 'PlatformInitiated' }
            { field: 'properties.cause', equals: 'UserInitiated' }
          ]
        }
        {
          anyOf: [
            { field: 'properties.currentHealthStatus', equals: 'Degraded' }
            { field: 'properties.currentHealthStatus', equals: 'Unavailable' }
          ]
        }
      ]
    }
    actions: { actionGroups: healthActions }
  }
}

var deleteAlerts = [
  { key: 'storage', operation: 'Microsoft.Storage/storageAccounts/delete', desc: 'Storage account deleted' }
  { key: 'appinsights', operation: 'Microsoft.Insights/Components/Delete', desc: 'Application Insights deleted' }
]

resource deletes 'Microsoft.Insights/activityLogAlerts@2020-10-01' = [for d in deleteAlerts: {
  name: 'sf-delete-${d.key}'
  location: 'global'
  tags: tags
  properties: {
    description: '${prefix}[AMBA] ${d.desc}'
    enabled: true
    scopes: [ factoryRgId ]
    condition: {
      allOf: [
        { field: 'category', equals: 'Administrative' }
        { field: 'operationName', equals: d.operation }
        { field: 'status', containsAny: [ 'succeeded' ] }
      ]
    }
    actions: { actionGroups: healthActions }
  }
}]

output alertCount int = length(services) * length(containerAppRules) + length(otherRules) + length(appiRules) + length(serviceHealthTypes) + 1 + length(deleteAlerts)
