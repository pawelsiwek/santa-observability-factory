// Stage `gateway` — the OpenTelemetry Collector gateway (Container App `otel-gateway`) that fans the factory's OTLP
// out to the Azure Monitor Workspace (metrics → SLIs) and, optionally, to Dynatrace (traces, logs, metrics).
// Config = infra/otel/gateway.yaml (+ gateway-dynatrace.yaml when a Dynatrace endpoint is given), handed to the
// collector through environment variables (`--config=env:…`), so the files in the repo are exactly what runs.
//
// Application Insights is NOT behind this gateway: the apps keep the in-process Azure Monitor exporter (metrics,
// Live Metrics, application map). Killing the gateway costs Dynatrace and the SLIs, never App Insights.
targetScope = 'resourceGroup'

import { factoryNames } from 'modules/naming.bicep'

param location string = resourceGroup().location
param factoryResourceGroupName string = resourceGroup().name
param tags object = {}

@description('Native OTLP metrics ingestion URL of the Azure Monitor Workspace: https://<dce>/dataCollectionRules/<dcr-immutable-id>/streams/Microsoft-OtelMetrics/otlp/v1/metrics (AMW → Data collection; see README "SLIs").')
param amwOtlpMetricsEndpoint string

@description('Dynatrace OTLP base URL (https://<environment-id>.live.dynatrace.com/api/v2/otlp — live., not apps.). Empty = metrics to AMW only.')
param dynatraceOtlpEndpoint string = ''
@secure()
@description('Dynatrace platform token (dt0s16…) with openpipeline:{traces,metrics,logs}:ingest; sent as Authorization: Bearer.')
param dynatraceApiToken string = ''

@description('opentelemetry-collector-contrib image. azure_auth needs ≥ 0.132.0.')
param collectorImage string = 'ghcr.io/open-telemetry/opentelemetry-collector-releases/opentelemetry-collector-contrib:0.148.0'

var names = factoryNames(uniqueString(subscription().id, factoryResourceGroupName))
var dynatrace = !empty(dynatraceOtlpEndpoint)

resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: names.identity
}

resource cae 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: names.containerAppsEnv
}

resource gateway 'Microsoft.App/containerApps@2025-01-01' = {
  name: 'otel-gateway'
  location: location
  tags: union(tags, { 'santa-service': 'otel-gateway' })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${uami.id}': {} }
  }
  properties: {
    environmentId: cae.id
    configuration: {
      activeRevisionsMode: 'Single'
      // Internal only: the apps reach it as http://otel-gateway (same environment), OTLP/HTTP on 4318.
      ingress: {
        external: false
        targetPort: 4318
        transport: 'http'
        allowInsecure: true
        traffic: [ { latestRevision: true, weight: 100 } ]
      }
      secrets: concat(
        [
          { name: 'gateway-yaml', value: loadTextContent('otel/gateway.yaml') }
          { name: 'gateway-dynatrace-yaml', value: loadTextContent('otel/gateway-dynatrace.yaml') }
        ],
        dynatrace ? [ { name: 'dt-api-token', value: dynatraceApiToken } ] : []
      )
    }
    template: {
      containers: [
        {
          name: 'otel-gateway'
          image: collectorImage
          args: concat(
            [ '--config=env:GATEWAY_CONFIG' ],
            dynatrace ? [ '--config=env:GATEWAY_DYNATRACE_CONFIG' ] : []
          )
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: concat(
            [
              { name: 'AZURE_CLIENT_ID', value: uami.properties.clientId }
              { name: 'AMW_OTLP_METRICS_ENDPOINT', value: amwOtlpMetricsEndpoint }
              { name: 'GATEWAY_CONFIG', secretRef: 'gateway-yaml' }
              { name: 'GATEWAY_DYNATRACE_CONFIG', secretRef: 'gateway-dynatrace-yaml' }
            ],
            dynatrace ? [
              { name: 'DT_OTLP_ENDPOINT', value: dynatraceOtlpEndpoint }
              { name: 'DT_API_TOKEN', secretRef: 'dt-api-token' }
            ] : []
          )
          probes: [
            { type: 'Startup', httpGet: { path: '/', port: 13133 }, initialDelaySeconds: 2, periodSeconds: 3, failureThreshold: 20 }
            { type: 'Liveness', httpGet: { path: '/', port: 13133 }, periodSeconds: 15, failureThreshold: 3 }
            { type: 'Readiness', httpGet: { path: '/', port: 13133 }, periodSeconds: 10, failureThreshold: 3 }
          ]
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

// Monitoring Metrics Publisher for id-santa-factory on the workspace's DCR is assigned by tools/deploy.sh (--amw-dcr-id):
// the default DCR of an Azure Monitor Workspace lives in a managed resource group, outside this deployment's scope.

output gatewayEndpoint string = 'http://otel-gateway'
