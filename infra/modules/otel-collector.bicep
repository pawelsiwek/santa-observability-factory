// D1 stub (HANDOFF §14): OpenTelemetry Collector sidecar for a future Azure Monitor Workspace
// (Prometheus metrics → SLIs). Not used in v1 — apps.bicep only adds it when enableOtelCollector=true.
// TODO(decision): D1 — when SLIs are switched on, mount a collector config (prometheusremotewrite → AMW
// ingestion endpoint, auth with the managed identity) and point the apps at OTEL_EXPORTER_OTLP_ENDPOINT.

@export()
@description('Sidecar container definition for a Container App template.')
func otelCollectorSidecar(amwIngestionEndpoint string, azureClientId string) object => {
  name: 'otel-collector'
  image: 'mcr.microsoft.com/azuremonitor/opentelemetry-collector:latest' // TODO(decision): pin an image (or otel/opentelemetry-collector-contrib) and version
  resources: {
    cpu: json('0.25')
    memory: '0.5Gi'
  }
  env: [
    { name: 'AMW_INGESTION_ENDPOINT', value: amwIngestionEndpoint }
    { name: 'AZURE_CLIENT_ID', value: azureClientId }
  ]
}

@export()
@description('Env var the app containers get when the sidecar is on (the Factory.Shared telemetry setup honours OTEL_EXPORTER_OTLP_ENDPOINT).')
var otlpEndpointEnv = { name: 'OTEL_EXPORTER_OTLP_ENDPOINT', value: 'http://localhost:4317' }
