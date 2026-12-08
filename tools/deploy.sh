#!/usr/bin/env bash
# Deploys the Santa Observable Factory (HANDOFF §10) stage by stage — bash port of tools/deploy.ps1.
# Works with macOS bash 3.2. Needs: az, git, curl. The `data` stage uses psql if present, else
# `az postgres flexible-server execute` (az installs its rdbms-connect extension by itself).
#
#   tools/deploy.sh                       # core → messaging → data → ai → apps
#   tools/deploy.sh -s apps -t 3f2a1bc    # redeploy apps with an existing image tag
#   tools/deploy.sh -s apps --skip-build  # deploy apps with :latest, no acr build
#   tools/deploy.sh -s observability      # after ~24 h of traffic (or click it in the portal)
#   tools/deploy.sh -s alerts [--alert-email you@example.com]   # AMBA metric alerts (Observability Agent input)
#   tools/deploy.sh -s oagent             # Azure Copilot Observability Agent (alerts → Azure Monitor issues)
#   tools/deploy.sh -s data --pg-sku Standard_D2ds_v4            # region has no Burstable capacity
#   tools/deploy.sh -s data --pg-location northeurope            # or put only Postgres elsewhere
#   tools/deploy.sh -s ai --chat-model gpt-5-mini:2025-08-07     # when the default chat model is retiring
#   tools/deploy.sh -s gateway --amw-metrics-endpoint <url> [--amw-dcr-id <id>] [--dynatrace-endpoint <url>]  # OTel gateway (SLIs, Dynatrace)
#   tools/deploy.sh -s ai --image-model gpt-image-1-mini:2025-10-06  # when the default image model is retiring
#
# Secrets never live in files: ELF_WRITER_KEY / TURNSTILE_SECRET / TURNSTILE_SITE_KEY come from the
# environment, else the values already on letters-api are reused, else ELF_WRITER_KEY is generated.
set -euo pipefail

STAGE=all
LOCATION=swedencentral
FACTORY_RG=rg-santa-factory
OBS_RG=rg-santa-observability
IMAGE_TAG=""
SKIP_BUILD=0
INCLUDE_OBS=0
SEQUENTIAL=0
PG_SKU=""      # e.g. Standard_B2s or Standard_D2ds_v4 when the region has no B1ms capacity
PG_LOCATION="" # e.g. northeurope — Postgres only, when the main region has no capacity at all
CHAT_MODEL=""  # name:version, e.g. gpt-4.1-mini:2025-04-14 or gpt-5-mini:2025-08-07
IMAGE_MODEL="" # name:version, e.g. gpt-image-2.5-sunburst:2026-09-08
MAI_MODEL=""   # name:version for the second painter, e.g. MAI-Image-2.6-Flash:2026-07-31; "none" skips it
DT_ENDPOINT="" # --dynatrace-endpoint https://<env>.live.dynatrace.com/api/v2/otlp (+ DT_API_TOKEN_FILE or DT_API_TOKEN in env): gateway's second destination
AMW_ENDPOINT="" # --amw-metrics-endpoint https://<dce>/dataCollectionRules/<id>/streams/Microsoft-OtelMetrics/otlp/v1/metrics (stage gateway)
AMW_DCR_ID=""   # --amw-dcr-id /subscriptions/…/dataCollectionRules/…: grants id-santa-factory Monitoring Metrics Publisher
ALERT_EMAILS="" # --alert-email a@x.com[,b@y.com] (stage alerts): action group receivers; empty = alerts without notifications
MANAGED_AGENT=0 # --managed-otel-agent: alternative to the gateway — Container Apps managed OpenTelemetry agent → Dynatrace (stage core)

usage() { sed -n '2,12p' "$0"; exit 1; }
while [ $# -gt 0 ]; do
  case "$1" in
    -s|--stage) STAGE="$2"; shift 2 ;;
    -l|--location) LOCATION="$2"; shift 2 ;;
    -t|--image-tag) IMAGE_TAG="$2"; shift 2 ;;
    --factory-rg) FACTORY_RG="$2"; shift 2 ;;
    --observability-rg) OBS_RG="$2"; shift 2 ;;
    --pg-sku) PG_SKU="$2"; shift 2 ;;
    --pg-location) PG_LOCATION="$2"; shift 2 ;;
    --chat-model) CHAT_MODEL="$2"; shift 2 ;;
    --image-model) IMAGE_MODEL="$2"; shift 2 ;;
    --mai-model) MAI_MODEL="$2"; shift 2 ;;
    --dynatrace-endpoint) DT_ENDPOINT="$2"; shift 2 ;;
    --amw-metrics-endpoint) AMW_ENDPOINT="$2"; shift 2 ;;
    --amw-dcr-id) AMW_DCR_ID="$2"; shift 2 ;;
    --managed-otel-agent) MANAGED_AGENT=1; shift ;;
    --alert-email) ALERT_EMAILS="$2"; shift 2 ;;
    --skip-build) SKIP_BUILD=1; shift ;;
    --include-observability) INCLUDE_OBS=1; shift ;;
    --sequential-build) SEQUENTIAL=1; shift ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done
case "$STAGE" in core|messaging|data|ai|apps|gateway|observability|alerts|oagent|agent|all) ;; *) echo "bad stage: $STAGE"; usage ;; esac

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MAIN_BICEP="$REPO_ROOT/infra/main.bicep"
MAIN_PARAMS="$REPO_ROOT/infra/main.parameters.json"
IDENTITY_NAME=id-santa-factory
POSTGRES_DB=factory

SERVICES="letters-web letters-api elf-reader workshop logistics elf-writer"
service_dir() {
  case "$1" in
    letters-web) echo LettersWeb ;; letters-api) echo LettersApi ;; elf-reader) echo ElfReader ;;
    workshop) echo Workshop ;; logistics) echo Logistics ;; elf-writer) echo ElfWriter ;;
  esac
}

step() { printf '\n\033[36m==> %s\033[0m\n' "$*"; }
die()  { printf '\033[31mERROR: %s\033[0m\n' "$*" >&2; exit 1; }
need() { command -v "$1" >/dev/null 2>&1 || die "$1 not found. $2"; }

need az "Install Azure CLI (brew install azure-cli)."
need git ""
need curl ""

# ---------- deployer ----------
ACCOUNT_TYPE=$(az account show --query user.type -o tsv)
SUBSCRIPTION=$(az account show --query id -o tsv)
if [ "$ACCOUNT_TYPE" = "user" ]; then
  DEPLOYER_ID=$(az ad signed-in-user show --query id -o tsv)
  DEPLOYER_NAME=$(az ad signed-in-user show --query userPrincipalName -o tsv)
  DEPLOYER_TYPE=User
else
  SP=$(az account show --query user.name -o tsv)
  DEPLOYER_ID=$(az ad sp show --id "$SP" --query id -o tsv)
  DEPLOYER_NAME=$(az ad sp show --id "$SP" --query displayName -o tsv)
  DEPLOYER_TYPE=ServicePrincipal
fi
echo "Deployer: $DEPLOYER_NAME ($DEPLOYER_TYPE) — subscription $SUBSCRIPTION — $LOCATION"

# ---------- helpers ----------
register_providers() {
  step "Registering resource providers (only the missing ones)"
  for ns in Microsoft.App Microsoft.OperationalInsights Microsoft.Insights Microsoft.ContainerRegistry \
            Microsoft.ManagedIdentity Microsoft.ServiceBus Microsoft.DBforPostgreSQL Microsoft.Storage \
            Microsoft.CognitiveServices Microsoft.Consumption Microsoft.CloudHealth Microsoft.Management \
            Microsoft.Relationships Microsoft.Monitor Microsoft.AlertsManagement; do
    state=$(az provider show --namespace "$ns" --query registrationState -o tsv 2>/dev/null || echo "")
    if [ "$state" != "Registered" ]; then
      echo "  $ns"
      az provider register --namespace "$ns" --wait -o none
    fi
  done
}

existing_secret() {  # app secret-name
  az containerapp secret show -g "$FACTORY_RG" -n "$1" --secret-name "$2" --query value -o tsv 2>/dev/null || true
}

# No `head` on an endless stream here: with pipefail the SIGPIPE'd producer fails the pipeline and set -e exits the script.
random_key() { head -c 48 /dev/urandom | base64 | tr -d '/+=\n' | cut -c1-32; }

json_escape() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'; }

default_image_tag() {
  sha=$(git -C "$REPO_ROOT" rev-parse --short HEAD 2>/dev/null || true)
  stamp=$(date -u +%Y%m%d%H%M%S)
  if [ -n "$sha" ]; then echo "$sha-$stamp"; else echo "$stamp"; fi
}

acr_name() {
  name=$(az acr list -g "$FACTORY_RG" --query "[?starts_with(name, 'acrsanta')].name | [0]" -o tsv)
  [ -n "$name" ] || die "No ACR in $FACTORY_RG — deploy the core stage first."
  echo "$name"
}

build_images() {  # tag
  tag="$1"; acr=$(acr_name)
  step "Building images in $acr with tag $tag"
  for svc in $SERVICES; do
    [ -f "$REPO_ROOT/src/$(service_dir "$svc")/Dockerfile" ] || die "Missing src/$(service_dir "$svc")/Dockerfile"
  done
  if [ "$SEQUENTIAL" = 1 ]; then
    for svc in $SERVICES; do
      echo "-- $svc"
      az acr build --registry "$acr" --image "$svc:$tag" --image "$svc:latest" \
        --file "$REPO_ROOT/src/$(service_dir "$svc")/Dockerfile" "$REPO_ROOT" --only-show-errors
    done
    return
  fi
  logdir=$(mktemp -d)
  for svc in $SERVICES; do
    (
      az acr build --registry "$acr" --image "$svc:$tag" --image "$svc:latest" \
        --file "$REPO_ROOT/src/$(service_dir "$svc")/Dockerfile" "$REPO_ROOT" --no-logs --only-show-errors \
        >"$logdir/$svc.log" 2>&1
      echo $? >"$logdir/$svc.rc"
    ) &
  done
  wait
  failed=""
  for svc in $SERVICES; do
    rc=$(cat "$logdir/$svc.rc" 2>/dev/null || echo 1)
    if [ "$rc" = 0 ]; then printf '  %-12s ok\n' "$svc"; else printf '  %-12s FAILED\n' "$svc"; failed="$failed $svc"; fi
  done
  if [ -n "$failed" ]; then
    for svc in $failed; do echo "---- $svc"; cat "$logdir/$svc.log"; done
    die "Image build failed for:$failed (re-run with --sequential-build for full logs)"
  fi
  rm -rf "$logdir"
}

deploy_stage() {  # stage tag [elfKey] [turnstileSecret]
  stg="$1"; tag="$2"; elf_key="${3:-}"; ts_secret="${4:-}"
  step "Deploying stage '$stg'"
  tmp=$(mktemp "${TMPDIR:-/tmp}/santa-params-XXXXXX")
  chmod 600 "$tmp"
  {
    echo '{ "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#",'
    echo '  "contentVersion": "1.0.0.0", "parameters": {'
    printf '  "stage": {"value": "%s"},\n' "$stg"
    printf '  "location": {"value": "%s"},\n' "$LOCATION"
    printf '  "factoryResourceGroupName": {"value": "%s"},\n' "$FACTORY_RG"
    printf '  "observabilityResourceGroupName": {"value": "%s"},\n' "$OBS_RG"
    printf '  "deployerObjectId": {"value": "%s"},\n' "$DEPLOYER_ID"
    printf '  "deployerPrincipalName": {"value": "%s"},\n' "$(json_escape "$DEPLOYER_NAME")"
    printf '  "deployerPrincipalType": {"value": "%s"},\n' "$DEPLOYER_TYPE"
    if [ -n "$PG_SKU" ]; then
      case "$PG_SKU" in Standard_B*) tier=Burstable ;; Standard_E*) tier=MemoryOptimized ;; *) tier=GeneralPurpose ;; esac
      printf '  "postgresSkuName": {"value": "%s"},\n' "$PG_SKU"
      printf '  "postgresSkuTier": {"value": "%s"},\n' "$tier"
    fi
    [ -n "$PG_LOCATION" ] && printf '  "postgresLocation": {"value": "%s"},\n' "$PG_LOCATION"
    if [ -n "$CHAT_MODEL" ]; then
      printf '  "chatModelName": {"value": "%s"},\n' "${CHAT_MODEL%%:*}"
      printf '  "chatModelVersion": {"value": "%s"},\n' "${CHAT_MODEL#*:}"
    fi
    if [ -n "$IMAGE_MODEL" ]; then
      printf '  "imageModelName": {"value": "%s"},\n' "${IMAGE_MODEL%%:*}"
      printf '  "imageModelVersion": {"value": "%s"},\n' "${IMAGE_MODEL#*:}"
    fi
    if [ "$MAI_MODEL" = none ]; then
      printf '  "deployMaiImage": {"value": false},\n'
    elif [ -n "$MAI_MODEL" ]; then
      printf '  "maiImageModelName": {"value": "%s"},\n' "${MAI_MODEL%%:*}"
      printf '  "maiImageModelVersion": {"value": "%s"},\n' "${MAI_MODEL#*:}"
    fi
    if [ -n "$DT_ENDPOINT" ]; then
      printf '  "dynatraceOtlpEndpoint": {"value": "%s"},\n' "$(json_escape "$DT_ENDPOINT")"
      printf '  "dynatraceApiToken": {"value": "%s"},\n' "$(json_escape "$DT_API_TOKEN")"
    fi
    [ "$MANAGED_AGENT" = 1 ] && printf '  "managedOtelAgent": {"value": true},\n'
    [ -n "$AMW_ENDPOINT" ] && printf '  "amwOtlpMetricsEndpoint": {"value": "%s"},\n' "$(json_escape "$AMW_ENDPOINT")"
    [ "$OTLP_GATEWAY" = 1 ] && printf '  "otlpGateway": {"value": true},\n'
    if [ -n "$ALERT_EMAILS" ]; then
      printf '  "alertEmails": {"value": ["%s"]},\n' "$(json_escape "$ALERT_EMAILS" | sed 's/ *, */","/g')"
    fi
    [ -n "${TURNSTILE_SITE_KEY:-}" ] && printf '  "turnstileSiteKey": {"value": "%s"},\n' "$(json_escape "$TURNSTILE_SITE_KEY")"
    [ -n "$elf_key" ] && printf '  "elfWriterKey": {"value": "%s"},\n' "$(json_escape "$elf_key")"
    [ -n "$ts_secret" ] && printf '  "turnstileSecret": {"value": "%s"},\n' "$(json_escape "$ts_secret")"
    printf '  "imageTag": {"value": "%s"}\n' "$tag"
    echo '} }'
  } >"$tmp"
  name="santa-$stg-$(date -u +%Y%m%d%H%M%S)"
  rc=0
  az deployment sub create --name "$name" --location "$LOCATION" \
    --template-file "$MAIN_BICEP" --parameters "$MAIN_PARAMS" --parameters "@$tmp" \
    --only-show-errors -o none || rc=$?
  rm -f "$tmp"
  [ "$rc" = 0 ] || die "stage '$stg' failed (deployment $name). Details: az deployment sub show -n $name"
}

init_postgres_principal() {
  step "Creating Postgres Entra role '$IDENTITY_NAME' and grants on database '$POSTGRES_DB'"
  if command -v psql >/dev/null 2>&1; then
    PG_MODE=psql
  else
    PG_MODE=az
    echo "psql not found — using 'az postgres flexible-server execute' (rdbms-connect extension)."
    if ! az extension show --name rdbms-connect -o none 2>/dev/null; then
      az extension add --name rdbms-connect --only-show-errors -o none \
        || die "Could not install the az extension 'rdbms-connect'. Install psql (brew install libpq) or run this stage in Azure Cloud Shell."
    fi
  fi
  pg_name=$(az postgres flexible-server list -g "$FACTORY_RG" --query "[0].name" -o tsv)
  pg_fqdn=$(az postgres flexible-server list -g "$FACTORY_RG" --query "[0].fullyQualifiedDomainName" -o tsv)
  [ -n "$pg_name" ] || die "No Postgres server in $FACTORY_RG."
  ip=$(curl -fsS --max-time 15 https://api.ipify.org | tr -d '[:space:]')
  rule="deploy-$(echo "$ip" | tr -c '0-9\n' '-')"
  echo "Temporary firewall rule $rule for $ip"
  az postgres flexible-server firewall-rule create -g "$FACTORY_RG" --name "$pg_name" \
    --rule-name "$rule" --start-ip-address "$ip" --end-ip-address "$ip" --only-show-errors -o none
  cleanup() {
    unset PGPASSWORD
    az postgres flexible-server firewall-rule delete -g "$FACTORY_RG" --name "$pg_name" --rule-name "$rule" --yes --only-show-errors -o none 2>/dev/null || true
  }
  trap cleanup EXIT
  export PGSSLMODE=require
  PGPASSWORD=$(az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv)
  export PGPASSWORD

  create_role=$(cat <<SQL
DO \$\$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$IDENTITY_NAME') THEN
    PERFORM pgaadauth_create_principal('$IDENTITY_NAME', false, false);
  END IF;
END
\$\$;
GRANT CONNECT, CREATE, TEMPORARY ON DATABASE $POSTGRES_DB TO "$IDENTITY_NAME";
SQL
)
  grant_schema=$(cat <<SQL
GRANT USAGE, CREATE ON SCHEMA public TO "$IDENTITY_NAME";
DO \$\$
BEGIN
  IF EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'factory') THEN
    EXECUTE 'GRANT ALL ON SCHEMA factory TO "$IDENTITY_NAME"';
    EXECUTE 'GRANT ALL ON ALL TABLES IN SCHEMA factory TO "$IDENTITY_NAME"';
    EXECUTE 'GRANT ALL ON ALL SEQUENCES IN SCHEMA factory TO "$IDENTITY_NAME"';
  END IF;
END
\$\$;
SQL
)
  run_sql() {  # dbname sql
    if [ "$PG_MODE" = psql ]; then
      printf '%s\n' "$2" | psql "host=$pg_fqdn port=5432 dbname=$1 user=$DEPLOYER_NAME sslmode=require" -v ON_ERROR_STOP=1 -q
    else
      sqlfile=$(mktemp "${TMPDIR:-/tmp}/santa-sql-XXXXXX"); printf '%s\n' "$2" >"$sqlfile"
      az postgres flexible-server execute --name "$pg_name" --admin-user "$DEPLOYER_NAME" --admin-password "$PGPASSWORD" \
        --database-name "$1" --file-path "$sqlfile" --only-show-errors -o none
      rc=$?; rm -f "$sqlfile"; return $rc
    fi
  }
  attempt=0
  until run_sql postgres "$create_role"; do
    attempt=$((attempt + 1))
    [ "$attempt" -lt 5 ] || die "Creating the Entra principal failed."
    echo "SQL failed (attempt $attempt), retrying in 20 s..."; sleep 20
  done
  run_sql "$POSTGRES_DB" "$grant_schema" || die "Granting schema rights failed."
  echo "Role $IDENTITY_NAME ready."
  cleanup; trap - EXIT
}

upload_media() {  # sleigh-cam clips → gifts/video on the storage account (public blob, long cache). Idempotent.
  st=$(az storage account list -g "$FACTORY_RG" --query "[?starts_with(name, 'stsanta')].name | [0]" -o tsv)
  [ -n "$st" ] || die "No storage account in $FACTORY_RG — deploy the data stage first."
  src="$REPO_ROOT/src/LettersWeb/wwwroot/video"
  [ -d "$src" ] || { echo "No $src — skipping media upload."; return 0; }
  step "Uploading sleigh-cam clips to $st/gifts/video"
  for kind in "*.mp4 video/mp4" "*.webp image/webp"; do
    set -- $kind
    az storage blob upload-batch --account-name "$st" --auth-mode login \
      --source "$src" --pattern "$1" --content-type "$2" --destination gifts --destination-path video --overwrite \
      --content-cache-control "public, max-age=31536000, immutable" --only-show-errors --output none
  done
}

grant_metrics_publisher() {  # id-santa-factory → Monitoring Metrics Publisher on the AMW's data collection rule
  [ -n "$AMW_DCR_ID" ] || { echo "No --amw-dcr-id: assign 'Monitoring Metrics Publisher' to $IDENTITY_NAME on the workspace's DCR yourself."; return 0; }
  pid=$(az identity show -g "$FACTORY_RG" -n "$IDENTITY_NAME" --query principalId -o tsv)
  step "Granting Monitoring Metrics Publisher on $AMW_DCR_ID"
  az role assignment create --assignee-object-id "$pid" --assignee-principal-type ServicePrincipal \
    --role "Monitoring Metrics Publisher" --scope "$AMW_DCR_ID" --only-show-errors -o none
}

show_endpoints() {
  web=$(az containerapp show -g "$FACTORY_RG" -n letters-web --query properties.configuration.ingress.fqdn -o tsv 2>/dev/null || true)
  api=$(az containerapp show -g "$FACTORY_RG" -n letters-api --query properties.configuration.ingress.fqdn -o tsv 2>/dev/null || true)
  [ -n "$web" ] && printf '\033[32mletters-web : https://%s\033[0m\n' "$web"
  [ -n "$api" ] && printf '\033[32mletters-api : https://%s\033[0m\n' "$api"
  return 0
}

# ---------- main ----------
if [ "$STAGE" = all ]; then
  STAGES="core messaging data ai apps"
  [ "$INCLUDE_OBS" = 1 ] && STAGES="$STAGES observability agent"
else
  STAGES="$STAGE"
fi

if [ -n "$DT_ENDPOINT" ]; then
  # Token from DT_API_TOKEN_FILE (e.g. pbpaste | tr -d '[:space:]' > ~/.dt-token; chmod 600) or DT_API_TOKEN — never an argument.
  if [ -n "${DT_API_TOKEN_FILE:-}" ]; then DT_API_TOKEN=$(cat "$DT_API_TOKEN_FILE"); fi
  [ -n "${DT_API_TOKEN:-}" ] || die "--dynatrace-endpoint needs DT_API_TOKEN_FILE (path) or DT_API_TOKEN in the environment (never on the command line)."
  # A pasted token often carries a CR/LF or a space; an HTTP header with one of those is rejected by the collector.
  DT_API_TOKEN=$(printf '%s' "$DT_API_TOKEN" | tr -d '[:space:]')
  case "$DT_API_TOKEN" in
    dt0*.*.*) ;;
    *) die "DT_API_TOKEN does not look like a Dynatrace token (dt0s16.XXXX.YYYY): check the paste." ;;
  esac
  case "$DT_ENDPOINT" in
    *.apps.dynatrace.com*) die "--dynatrace-endpoint must use <env>.live.dynatrace.com, not .apps. (the apps host returns 404 for OTLP)." ;;
  esac
fi
if [ "$STAGE" = gateway ] && [ -z "$AMW_ENDPOINT" ]; then die "stage gateway needs --amw-metrics-endpoint (AMW → Data collection: DCE + DCR immutable id, stream Microsoft-OtelMetrics)."; fi
OTLP_GATEWAY=0
case " $STAGES " in *" core "*) register_providers ;; esac

if [ -z "$IMAGE_TAG" ]; then
  if [ "$SKIP_BUILD" = 1 ]; then IMAGE_TAG=latest; else IMAGE_TAG=$(default_image_tag); fi
fi

started=$(date +%s)
for s in $STAGES; do
  elf_key=""; ts_secret=""
  case "$s" in
    apps)
      [ "$SKIP_BUILD" = 1 ] || build_images "$IMAGE_TAG"
      upload_media
      # When the otel-gateway collector exists, every app exports OTLP to it (next to App Insights).
      if az containerapp show -g "$FACTORY_RG" -n otel-gateway --query name -o tsv >/dev/null 2>&1; then
        OTLP_GATEWAY=1; echo "otel-gateway found: apps will export OTLP to http://otel-gateway"
      fi
      elf_key="${ELF_WRITER_KEY:-}"
      [ -n "$elf_key" ] || elf_key=$(existing_secret letters-api elf-writer-key)
      if [ -z "$elf_key" ]; then echo "ELF_WRITER_KEY not set and none deployed yet — generating a new one."; elf_key=$(random_key); fi
      ts_secret="${TURNSTILE_SECRET:-}"
      [ -n "$ts_secret" ] || ts_secret=$(existing_secret letters-api turnstile-secret)
      [ -n "$ts_secret" ] || echo "WARNING: TURNSTILE_SECRET not set — letters-api runs without Turnstile."
      ;;
    observability)
      echo "WARNING: health model dynamic thresholds need ~24 h of traffic history. Deploying anyway."
      ;;
  esac
  deploy_stage "$s" "$IMAGE_TAG" "$elf_key" "$ts_secret"
  [ "$s" = data ] && init_postgres_principal
  [ "$s" = gateway ] && grant_metrics_publisher
  [ "$s" = apps ] && show_endpoints
done

elapsed=$(( $(date +%s) - started ))
step "Done in $((elapsed / 60))m $((elapsed % 60))s (stages: $STAGES)"
if [ "$STAGE" = all ] && [ "$INCLUDE_OBS" = 0 ]; then
  echo "Next: after ~24 h of traffic run  tools/deploy.sh -s observability  and  -s agent  (or set them up in the portal)."
fi
