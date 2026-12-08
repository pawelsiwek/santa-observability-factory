#!/usr/bin/env bash
# Fault injection for the Santa Observable Factory (HANDOFF §8) — bash + Azure CLI, no PowerShell.
# Works with the bash 3.2 that ships with macOS (call it from zsh as `tools/chaos.sh ...`).
#
#   tools/chaos.sh F1 inject              # AI quota too small for the peak
#   tools/chaos.sh F1 revert
#   tools/chaos.sh F5 revert --note "cap raised to 150, approved by finance"
#   tools/chaos.sh status                 # active faults + current knob values
#   tools/chaos.sh F2 inject --dry-run    # print the changes, touch nothing
#
#   F1  AI quota too small            image deployment (workshop's OPENAI_IMAGE_DEPLOYMENT, default elf-paint) capacity → 1; elf-writer BURST=christmas-eve, REAL_IMAGE_RATIO=0.2
#   F2  Bad revision → OOM kills      new workshop revision ELF_COUNT=50, WS_IMAGE_BUFFER_MB=64, 0.5 Gi, 100 % traffic
#   F3  Storage firewall drift        storage default action → Deny, no rule for Container Apps
#   F4  Flaky elf-reader model        elf-reader ER_LATENCY_MS=4000, ER_FAIL_RATE=0.3
#   F5  Daily image budget exhausted  workshop IMAGE_DAILY_CAP=10
#   F6  Fix that breaks               workshop pinned to 10 replicas × pool 10 > Postgres max_connections 50
#
# Options: --note "text" (appended to chaos.log), --force (skip the one-fault-at-a-time guard),
#          --keep-previous-active (F2: leave the old workshop revision running), --dry-run.
# Env:     CHAOS_RG (default rg-santa-factory), CHAOS_LOG (default <repo>/chaos.log),
#          CHAOS_STATE_DIR (default <repo>/tools/.chaos-state).
#
# Every inject/revert appends "<UTC time> <scenario> <action> [# note]" to chaos.log for the video clock overlay.
# What revert needs (previous values, revision names) is kept in the state dir; without it revert falls back to
# the healthy defaults from HANDOFF §3 / infra/apps.bicep.

set -euo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
RG=${CHAOS_RG:-rg-santa-factory}
LOG=${CHAOS_LOG:-$ROOT/chaos.log}
STATE=${CHAOS_STATE_DIR:-$ROOT/tools/.chaos-state}
ALL="F1 F2 F3 F4 F5 F6"

# Healthy defaults (HANDOFF §3 / infra/apps.bicep).
H_IMAGE_CAPACITY=2
H_BURST=off
H_REAL_IMAGE_RATIO=0.01
H_ER_LATENCY_MS=0
H_ER_FAIL_RATE=0
H_IMAGE_DAILY_CAP=150
H_MIN_REPLICAS=1
H_MAX_REPLICAS=8
H_POOL=10
H_STORAGE_ACTION=Allow

usage() { sed -n '2,24p' "$0" | sed 's/^# \{0,1\}//'; exit "${1:-0}"; }

SCENARIO=${1:-}
ACTION=${2:-}
[ -z "$SCENARIO" ] && usage 2
[ "$SCENARIO" = "-h" ] || [ "$SCENARIO" = "--help" ] && usage 0
if [ "$SCENARIO" = "status" ]; then ACTION=status; shift; else shift 2 || usage 2; fi

NOTE="" FORCE=0 KEEP_PREV=0 DRY=0
while [ $# -gt 0 ]; do
  case "$1" in
    --note) NOTE=${2:-}; shift 2 ;;
    --force) FORCE=1; shift ;;
    --keep-previous-active) KEEP_PREV=1; shift ;;
    --dry-run) DRY=1; shift ;;
    -h|--help) usage 0 ;;
    *) echo "unknown option: $1" >&2; usage 2 ;;
  esac
done

case "$ACTION" in inject|revert|status) ;; *) echo "action must be inject, revert or status" >&2; usage 2 ;; esac
if [ "$ACTION" != status ]; then
  case " $ALL " in *" $SCENARIO "*) ;; *) echo "scenario must be one of: $ALL" >&2; usage 2 ;; esac
fi

command -v az >/dev/null 2>&1 || { echo "Azure CLI (az) not found — brew install azure-cli" >&2; exit 1; }
mkdir -p "$STATE"

# ---------- helpers ----------
step() { printf '\033[36m==> %s\033[0m\n' "$*"; }
info() { printf '  %s\n' "$*"; }
warn() { printf '\033[33mWARNING: %s\033[0m\n' "$*" >&2; }
die()  { printf '\033[31mERROR: %s\033[0m\n' "$*" >&2; exit 1; }

# Reads always run; writes are skipped (printed) with --dry-run.
azr() { az "$@" --only-show-errors; }
azw() {
  if [ "$DRY" = 1 ]; then info "[dry-run] az $*"; return 0; fi
  az "$@" --only-show-errors -o none
}

st_set() { if [ "$DRY" = 0 ]; then printf '%s' "$3" > "$STATE/$1.$2"; fi; }   # st_set F1 key value (not in dry-run)
st_get() { if [ -f "$STATE/$1.$2" ]; then cat "$STATE/$1.$2"; else printf '%s' "${3:-}"; fi; }
st_del() { rm -f "$STATE/$1".*; }
is_active() { [ -f "$STATE/$1.active" ]; }

get_env() {  # get_env <app> <VAR>
  azr containerapp show -g "$RG" -n "$1" \
    --query "properties.template.containers[0].env[?name=='$2'].value | [0]" -o tsv
}
set_env() {  # set_env <app> VAR=value ...
  local app=$1; shift
  info "$app: $*"
  azw containerapp update -g "$RG" -n "$app" --set-env-vars "$@"
}
save_env() { # save_env <scenario> <app> VAR ...  → remembers current values for revert
  local sc=$1 app=$2 var val; shift 2
  for var in "$@"; do
    val=$(get_env "$app" "$var")
    st_set "$sc" "env.$app.$var" "$val"
  done
}
saved_or() { # saved_or <scenario> <app> <VAR> <default>  → "VAR=value"
  local v; v=$(st_get "$1" "env.$2.$3")
  [ -z "$v" ] || [ "$v" = "None" ] && v=$4
  printf '%s=%s' "$3" "$v"
}

ai_account() {
  local n; n=$(azr cognitiveservices account list -g "$RG" --query "[?kind=='AIServices'].name | [0]" -o tsv)
  [ -n "$n" ] || die "no AIServices account in $RG"; printf '%s' "$n"
}
storage_account() {
  local n; n=$(azr storage account list -g "$RG" --query "[?starts_with(name, 'stsanta')].name | [0]" -o tsv)
  [ -n "$n" ] || die "no stsanta* storage account in $RG"; printf '%s' "$n"
}
image_deployment() { # the deployment the workshop paints with
  local d; d=$(get_env workshop OPENAI_IMAGE_DEPLOYMENT)
  { [ -z "$d" ] || [ "$d" = None ]; } && d=elf-paint
  printf '%s' "$d"
}
image_capacity() { # image_capacity <ai> [new]  → prints the current capacity, sets the new one if given
  local ai=$1 dep name version format sku cap
  dep=$(image_deployment)
  read -r name version format sku cap <<EOF
$(azr cognitiveservices account deployment show -g "$RG" -n "$ai" --deployment-name "$dep" \
    --query "[properties.model.name, properties.model.version, properties.model.format, sku.name, sku.capacity]" -o tsv | tr '\n' ' ')
EOF
  [ -n "${cap:-}" ] || die "cannot read image deployment $dep on $ai"
  if [ -n "${2:-}" ]; then
    info "$dep capacity $cap -> $2" >&2
    # `deployment create` on an existing deployment updates it in place.
    azw cognitiveservices account deployment create -g "$RG" -n "$ai" --deployment-name "$dep" \
      --model-name "$name" --model-version "$version" --model-format "$format" --sku-name "$sku" --sku-capacity "$2"
  fi
  printf '%s' "$cap"
}

log_line() {
  local line; line="$(date -u +%Y-%m-%dT%H:%M:%SZ) $SCENARIO $ACTION"
  [ -n "$NOTE" ] && line="$line # $NOTE"
  [ "$DRY" = 1 ] && line="$line # dry-run"
  printf '%s\n' "$line" >> "$LOG"
  info "logged to $LOG: $line"
}

# ---------- status ----------
if [ "$ACTION" = status ]; then
  step "Santa factory faults ($RG)"
  for f in $ALL; do
    if is_active "$f"; then info "$f ACTIVE since $(st_get "$f" injectedAtUtc)"; fi
  done
  info "elf-writer  BURST=$(get_env elf-writer BURST)  REAL_IMAGE_RATIO=$(get_env elf-writer REAL_IMAGE_RATIO)"
  info "elf-reader  ER_LATENCY_MS=$(get_env elf-reader ER_LATENCY_MS)  ER_FAIL_RATE=$(get_env elf-reader ER_FAIL_RATE)"
  info "workshop    IMAGE_DAILY_CAP=$(get_env workshop IMAGE_DAILY_CAP)  ELF_COUNT=$(get_env workshop ELF_COUNT)  POSTGRES_MAX_POOL_SIZE=$(get_env workshop POSTGRES_MAX_POOL_SIZE)"
  info "workshop    replicas $(azr containerapp show -g "$RG" -n workshop --query "[properties.template.scale.minReplicas, properties.template.scale.maxReplicas]" -o tsv | tr '\n' '-' | sed 's/-$//')"
  info "storage     default action $(azr storage account show -g "$RG" -n "$(storage_account)" --query networkRuleSet.defaultAction -o tsv)"
  info "$(image_deployment) capacity $(image_capacity "$(ai_account)")"
  exit 0
fi

# ---------- guards (inject only) ----------
if [ "$ACTION" = inject ] && [ "$FORCE" = 0 ]; then
  active=""
  for f in $ALL; do [ "$f" != "$SCENARIO" ] && is_active "$f" && active="$active $f"; done
  active=${active# }
  if [ -n "$active" ] && ! { [ "$SCENARIO" = F6 ] && [ "$active" = F1 ]; }; then
    die "scenario(s) $active still active — revert first (one fault at a time) or use --force"
  fi
  is_active "$SCENARIO" && die "$SCENARIO is already injected — revert it first or use --force"
  now=$(date +%s); last=0
  for f in $ALL; do t=$(st_get "$f" injectedAt 0); [ "$t" -gt "$last" ] && last=$t; done
  if [ "$last" -gt 0 ] && [ $(( (now - last) / 60 )) -lt 20 ]; then
    warn "last inject was $(( (now - last) / 60 )) min ago — HANDOFF §8 asks for >= 20 min between faults"
  fi
fi

step "$SCENARIO $ACTION ($RG)$([ "$DRY" = 1 ] && echo ' [dry-run]')"

case "$SCENARIO-$ACTION" in

  # ---------------- F1: AI quota ----------------
  F1-inject)
    ai=$(ai_account)
    save_env F1 elf-writer BURST REAL_IMAGE_RATIO
    # Assigned first, so a failure stops the script (inside an argument it would be ignored).
    cap=$(image_capacity "$ai" 1)
    st_set F1 imageCapacity "$cap"
    set_env elf-writer BURST=christmas-eve REAL_IMAGE_RATIO=0.2
    ;;
  F1-revert)
    ai=$(ai_account)
    cap=$(st_get F1 imageCapacity "$H_IMAGE_CAPACITY")
    [ "$cap" -lt "$H_IMAGE_CAPACITY" ] 2>/dev/null && cap=$H_IMAGE_CAPACITY
    image_capacity "$ai" "$cap" >/dev/null
    set_env elf-writer "$(saved_or F1 elf-writer BURST "$H_BURST")" "$(saved_or F1 elf-writer REAL_IMAGE_RATIO "$H_REAL_IMAGE_RATIO")"
    ;;

  # ---------------- F2: bad revision → OOM ----------------
  F2-inject)
    prev=$(azr containerapp show -g "$RG" -n workshop --query properties.latestReadyRevisionName -o tsv)
    [ -n "$prev" ] || die "workshop has no ready revision"
    suffix="bad-$(date -u +%m%d%H%M)"
    st_set F2 previousRevision "$prev"
    st_set F2 badRevision "workshop--$suffix"
    info "previous revision: $prev"
    azw containerapp revision set-mode -g "$RG" -n workshop --mode multiple
    # HANDOFF says 0.25 Gi; Container Apps consumption's smallest pair is 0.25 vCPU / 0.5 Gi.
    # ELF_COUNT=50 × WS_IMAGE_BUFFER_MB=64 (3.2 GB) still OOMs at 0.5 Gi.
    azw containerapp update -g "$RG" -n workshop --revision-suffix "$suffix" \
      --set-env-vars ELF_COUNT=50 WS_IMAGE_BUFFER_MB=64 --cpu 0.25 --memory 0.5Gi
    azw containerapp ingress traffic set -g "$RG" -n workshop --revision-weight "workshop--$suffix=100" "$prev=0"
    # Workers pull from the queue whatever the HTTP weight: an active old revision would keep painting and hide the fault.
    if [ "$KEEP_PREV" = 0 ]; then
      azw containerapp revision deactivate -g "$RG" -n workshop --revision "$prev"
    fi
    info "bad revision: workshop--$suffix (100 % traffic)"
    ;;
  F2-revert)
    prev=$(st_get F2 previousRevision)
    bad=$(st_get F2 badRevision)
    if [ -z "$prev" ] || [ -z "$bad" ]; then
      revs=$(azr containerapp revision list -g "$RG" -n workshop --all --query "sort_by([], &properties.createdTime)[].name" -o tsv)
      [ -z "$bad" ]  && bad=$(printf '%s\n' "$revs" | grep -- '--bad-' | tail -n 1 || true)
      [ -z "$prev" ] && prev=$(printf '%s\n' "$revs" | grep -v -- '--bad-' | tail -n 1 || true)
    fi
    [ -n "$prev" ] || die "cannot find the previous workshop revision"
    info "routing back to $prev, deactivating ${bad:-<none>}"
    azw containerapp revision activate -g "$RG" -n workshop --revision "$prev"
    if [ -n "$bad" ]; then
      azw containerapp ingress traffic set -g "$RG" -n workshop --revision-weight "$prev=100" "$bad=0"
      azw containerapp revision deactivate -g "$RG" -n workshop --revision "$bad"
    else
      azw containerapp ingress traffic set -g "$RG" -n workshop --revision-weight "$prev=100"
    fi
    # Stays in multiple-revision mode (single mode would re-activate the latest = bad revision);
    # the next apps deployment puts it back to single mode with a fresh revision.
    ;;

  # ---------------- F3: storage firewall drift ----------------
  F3-inject)
    st=$(storage_account)
    st_set F3 storageAccount "$st"
    st_set F3 defaultAction "$(azr storage account show -g "$RG" -n "$st" --query networkRuleSet.defaultAction -o tsv)"
    st_set F3 bypass "$(azr storage account show -g "$RG" -n "$st" --query networkRuleSet.bypass -o tsv)"
    # Deny with no IP / VNet rule for Container Apps: workshop gets 403 on upload; Storage itself stays healthy.
    azw storage account update -g "$RG" -n "$st" --default-action Deny --bypass AzureServices
    info "$st network default action $(st_get F3 defaultAction) -> Deny"
    ;;
  F3-revert)
    st=$(st_get F3 storageAccount); [ -n "$st" ] || st=$(storage_account)
    action=$(st_get F3 defaultAction "$H_STORAGE_ACTION"); [ "$action" = Deny ] && action=$H_STORAGE_ACTION
    bypass=$(st_get F3 bypass AzureServices); [ -n "$bypass" ] || bypass=AzureServices
    azw storage account update -g "$RG" -n "$st" --default-action "$action" --bypass "$bypass"
    info "$st network default action -> $action"
    ;;

  # ---------------- F4: flaky elf-reader ----------------
  F4-inject)
    save_env F4 elf-reader ER_LATENCY_MS ER_FAIL_RATE
    set_env elf-reader ER_LATENCY_MS=4000 ER_FAIL_RATE=0.3
    ;;
  F4-revert)
    set_env elf-reader "$(saved_or F4 elf-reader ER_LATENCY_MS "$H_ER_LATENCY_MS")" "$(saved_or F4 elf-reader ER_FAIL_RATE "$H_ER_FAIL_RATE")"
    ;;

  # ---------------- F5: image budget ----------------
  F5-inject)
    save_env F5 workshop IMAGE_DAILY_CAP
    set_env workshop IMAGE_DAILY_CAP=10
    ;;
  F5-revert)
    set_env workshop "$(saved_or F5 workshop IMAGE_DAILY_CAP "$H_IMAGE_DAILY_CAP")"
    ;;

  # ---------------- F6: scale-out exhausts Postgres connections ----------------
  F6-inject)
    read -r min max <<EOF
$(azr containerapp show -g "$RG" -n workshop --query "[properties.template.scale.minReplicas, properties.template.scale.maxReplicas]" -o tsv | tr '\n' ' ')
EOF
    st_set F6 minReplicas "${min:-$H_MIN_REPLICAS}"
    st_set F6 maxReplicas "${max:-$H_MAX_REPLICAS}"
    save_env F6 workshop POSTGRES_MAX_POOL_SIZE
    # 10 replicas × Maximum Pool Size 10 = 100 > max_connections 50 on B1ms.
    azw containerapp update -g "$RG" -n workshop --min-replicas 10 --max-replicas 10 --set-env-vars POSTGRES_MAX_POOL_SIZE=10
    info "workshop replicas ${min:-?}-${max:-?} -> 10-10, pool 10"
    ;;
  F6-revert)
    min=$(st_get F6 minReplicas "$H_MIN_REPLICAS"); max=$(st_get F6 maxReplicas "$H_MAX_REPLICAS")
    pool=$(saved_or F6 workshop POSTGRES_MAX_POOL_SIZE "$H_POOL")
    azw containerapp update -g "$RG" -n workshop --min-replicas "$min" --max-replicas "$max" --set-env-vars "$pool"
    info "workshop replicas -> $min-$max, $pool"
    ;;
esac

if [ "$DRY" = 0 ]; then
  if [ "$ACTION" = inject ]; then
    st_set "$SCENARIO" active 1
    st_set "$SCENARIO" injectedAt "$(date +%s)"
    st_set "$SCENARIO" injectedAtUtc "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  else
    st_del "$SCENARIO"
  fi
fi
log_line
