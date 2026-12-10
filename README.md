# Santa Observable Factory

A demo factory for the Festive Tech Calendar 2026 session
**"Observability on Azure alone. In 2027, is that finally a statement rather than a question?"**

Children write a letter to Santa in their own words. An elf (GPT-4o-mini) reads it and works out the
gift, the workshop (gpt-image-1) paints it, and sleighs leave on a timetable to deliver it. Every stage is
its own container with a queue in front of it, so the whole thing can be observed end to end with
OpenTelemetry, modelled as an Azure Monitor health model, broken on purpose and repaired by Azure SRE Agent.

```
child / elf-writer ──HTTP──▶ letters-web ──HTTP──▶ letters-api ──▶ [topic: letters]
                                                                         │ sub: elf-reader
                                                                         ▼
                                                                    elf-reader ──(gpt-4o-mini)──▶ [queue: gift-specs]
                                                                                                        │
                                                                                                        ▼
                                                                                                    workshop ──(gpt-image-1)──▶ Blob Storage
                                                                                                        │
                                                                                                        ▼
                                                                                              [queue: finished-goods]
                                                                                                        │
                                                                                                        ▼
                                                                                                    logistics ──(timetable)──▶ sleighs, delivered
PostgreSQL "factory" ◀── letters-api, elf-reader, workshop, logistics
OpenTelemetry ──▶ Application Insights ◀── all services
```

| Service | What it does |
| --- | --- |
| `letters-web` | The kid-facing site (Razor Pages, "ugly Christmas sweater" look): write a letter, track it, the gallery, North Pole Ops |
| `letters-api` | Validates letters (Turnstile, Content Safety, per-IP rate limits), stores them, publishes `LetterReceived`; read APIs for the site |
| `elf-reader` | Reads the letter with GPT-4o-mini (strict JSON schema) → gift title, image prompt, nice/naughty |
| `workshop` | Paints the gift with gpt-image-1 under a hard daily cap, or draws from a cached pool for synthetic letters |
| `logistics` | Puts gifts on regional shelves, runs the sleigh timetable, lands sleighs and marks gifts delivered |
| `elf-writer` | Synthetic traffic: Poisson arrivals with a daily rhythm and bursts; seeds 24 h of history on first start |

The spec is [`HANDOFF.md`](HANDOFF.md); conventions are in [`CLAUDE.md`](CLAUDE.md).

## Run it locally

Requirements: Docker, .NET 10 SDK (for build/test only).

```bash
docker compose up --build
```

- Site: http://localhost:8080 — write a letter and follow it on `/track/{id}`.
- API: http://localhost:5080/api/stats
- Telemetry: http://localhost:18888 (Aspire dashboard — traces, metrics, structured logs over OTLP).

Locally everything runs on emulators (Postgres, Azurite, Service Bus emulator). Timings are compressed
(sleighs every 2 minutes, short flights, 20 s painting) so a letter is delivered in a few minutes. Without
`AZURE_OPENAI_ENDPOINT`, an offline elf and the bundled sample pictures stand in for the models.

Or with the .NET Aspire AppHost (same emulators, services run as projects, dashboard included):

```bash
dotnet run --project src/AppHost      # dashboard http://localhost:15180, api http://localhost:5080
```

```bash
dotnet build && dotnet test      # unit tests + one pipeline integration test (needs Docker)
```

Set `FACTORY_SKIP_INTEGRATION=1` to skip the integration test.

## Deploy to Azure

Bicep only (`infra/`). Two equivalent drivers — bash (macOS/Linux, needs only `az`, `git`, `curl`; `psql` optional) or PowerShell. Both also run as-is in Azure Cloud Shell:

```bash
tools/deploy.sh                           # core → messaging → data → ai → apps
tools/deploy.sh -s apps -t <tag>          # stages: core | messaging | data | ai | apps | gateway | observability | alerts | oagent | agent | all
tools/deploy.sh -s apps --skip-build      # deploy :latest without building
tools/deploy.sh -l westeurope             # other region

pwsh tools/deploy.ps1 -Stage all          # same stages, PowerShell 7
pwsh tools/destroy.ps1
```

Without `psql`, the `data` stage creates the Postgres Entra role through `az postgres flexible-server execute` (the `rdbms-connect` extension installs itself into `~/.azure`).

Deploy `observability` only after about 24 h of traffic: dynamic thresholds need history.

## Two painters

`ai` creates two image deployments on the Foundry account: `elf-paint` (OpenAI `gpt-image-2.5-sunburst`) and
`elf-paint-mai` (Microsoft `MAI-Image-2.6-Flash`). The workshop uses `elf-paint` by default; switch without a rebuild:

```bash
az containerapp update -g rg-santa-factory -n workshop \
  --set-env-vars OPENAI_IMAGE_DEPLOYMENT=elf-paint-mai OPENAI_IMAGE_API_STYLE=v1     # Microsoft model
az containerapp update -g rg-santa-factory -n workshop \
  --set-env-vars OPENAI_IMAGE_DEPLOYMENT=elf-paint OPENAI_IMAGE_API_STYLE=deployments  # back to OpenAI
```

`tools/deploy.sh -s ai --mai-model none` skips the second deployment.

## Alerts and the Observability Agent

`tools/deploy.sh -s alerts [--alert-email you@example.com]` deploys metric alert rules from
[Azure Monitor Baseline Alerts](https://azure.github.io/azure-monitor-baseline-alerts) into `rg-santa-observability`:
Container Apps (CPU, memory, restarts, replicas per app), Service Bus (backlog and dead letters per entity, errors,
throttling), PostgreSQL (CPU, memory, storage, connections, failed connections, alive, deadlocks), Storage
(availability, blob latency), Azure OpenAI (errors, 429s, success rate, blocked calls) and three dynamic-threshold rules on
Application Insights. Thresholds that AMBA sizes for bigger SKUs are scaled to this workload and marked
`TODO(decision)` in `infra/alerts.bicep`. Like AMBA's landing-zone pattern it also adds Service Health (incident,
maintenance, security, action required) and Resource Health activity log alerts plus delete alerts for Storage and
Application Insights, and sends notifications through one action group attached by an alert processing rule
(`apr-santa-factory`, matching the `[santa-factory]` prefix in each rule's description) rather than per rule.
It is plain Bicep, not the AMBA Azure Policy initiative: one workload in one subscription.

The Azure Copilot Observability Agent (preview) turns those alerts into Azure Monitor issues and investigates them.
`tools/deploy.sh -s oagent` deploys it from `infra/observability-agent.bicep` (exported from the portal setup):
agent `santa-observability` in Sweden Central, issues stored in the Azure Monitor workspace `santa-factory-workspace`,
system-assigned identity with Monitoring Contributor on the subscription, the six Container Apps, otel-gateway,
Azure OpenAI, PostgreSQL and Service Bus as monitored resources, autonomous issue creation and investigation, and the
custom instructions in `infra/observability-agent-instructions.txt`. The agent and its workspace must be in the same
region; automatic investigations are billable (up to 500 AAC each, `autoInvestigation=false` turns them off).
Portal alternative: **Observability Agents → Create** with the same values.

## Break it on purpose

Bash + Azure CLI (macOS / Linux, works from zsh; needs only `az`, logged in with `az login`):

```bash
tools/chaos.sh F1 inject
tools/chaos.sh F1 revert
tools/chaos.sh F5 revert --note "cap raised to 150, approved by finance"
tools/chaos.sh status              # active faults + current knob values
tools/chaos.sh F2 inject --dry-run # print the az calls, change nothing
```

One fault at a time (F6 may go on top of F1); `--force` skips that guard. Resource group from `CHAOS_RG`
(default `rg-santa-factory`). The PowerShell version does the same: `pwsh tools/chaos.ps1 -Scenario F1 -Action inject`.

| # | Scenario | What you should see |
| --- | --- | --- |
| F1 | Image model quota too small for the peak | 429s, `gift-specs` grows, Workshop Degraded → Unhealthy |
| F2 | Bad workshop revision → OOM kills | Restarts climbing, OOMKilled, throughput → 0 |
| F3 | Storage firewall drift | 403 on blob upload, backlog grows, Activity Log shows who changed it |
| F4 | Flaky elf-reader model | dependency failures, tracking shows "waiting for an elf" |
| F5 | Daily image budget exhausted | everything green, but `waiting_budget` events and on-time burning |
| F6 | The fix that breaks | too many Postgres connections after scaling out |

Every inject/revert is appended to `chaos.log` with a UTC timestamp.

### Investigate elf-reader slowdown (F4)

F4 deliberately adds 4 seconds per message and a 30% failure rate. The knob values are not
included in telemetry, so correlate the chaos log and revision timing with the live configuration
before attributing a slowdown to F4. The script's active-fault state is local to the machine that
ran it; `status` alone cannot establish whether a fault is active.

If F4 is unintended, use the same resource group as the deployment and revert it:

```bash
export CHAOS_RG=rg-santa-factory # replace if deployed elsewhere
tools/chaos.sh F4 revert
az containerapp show -g "$CHAOS_RG" -n elf-reader \
  --query "properties.template.containers[0].env[?name=='ER_LATENCY_MS' || name=='ER_FAIL_RATE'].{name:name,value:value}" -o table
az containerapp revision list -g "$CHAOS_RG" -n elf-reader --all \
  --query "[].{name:name,active:properties.active,runningState:properties.runningState}" -o table
```

Revert restores locally saved pre-injection values, or zero when no state is available. If either
value is still nonzero and the fault is unintended, explicitly restore the healthy defaults:

```bash
az containerapp update -g "$CHAOS_RG" -n elf-reader --set-env-vars ER_LATENCY_MS=0 ER_FAIL_RATE=0
```

After any update, repeat the revision list and inspect the newest and any other active revisions
(replace the revision name for each):

```bash
REVISION=elf-reader--replace-with-revision-name
az containerapp revision show -g "$CHAOS_RG" -n elf-reader --revision "$REVISION" \
  --query "properties.template.containers[0].env[?name=='ER_LATENCY_MS' || name=='ER_FAIL_RATE'].{name:name,value:value}" -o table
```

Verify the newest revision is healthy and running with both values at zero. Worker revisions can
consume messages even without HTTP traffic, so investigate active older revisions before retiring
them. Confirm message processing latency and chaos warnings return to normal and the related
Dynatrace problems close. A repository change alone does not revert the running Container App.

If F4 is an intended exercise, record it in `chaos.log` and close the related problems as expected:

```bash
printf '%s F4 expected # intentional exercise\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" >> chaos.log
```

Review the Dynatrace slowdown baseline and problem grouping across revisions so a standing injected
level does not repeatedly raise problems; preserve detection of genuine slowdowns outside the exercise.

## Configuration

All services read environment variables; names live in [`src/Factory.Shared/FactoryEnv.cs`](src/Factory.Shared/FactoryEnv.cs)
and the chaos knobs in each service's `Options.cs`. Every chaos knob has a healthy default and changes nothing unless set.

| Service | Knobs (default) |
| --- | --- |
| letters-web | `MEDIA_BASE_URL` (`/video`), `SOURCE_URL` (unset) |
| letters-api | `CHAOS_LATENCY_MS` (0), `CHAOS_ERROR_RATE` (0), `LETTER_LATENCY_SLO_MS` (500, threshold for `letters_submitted_total{speed}`) |
| elf-reader | `ER_LATENCY_MS` (0), `ER_FAIL_RATE` (0), `ER_SYNTHETIC_MODEL_RATIO` (1) |
| workshop | `ELF_COUNT` (4), `PRODUCTION_SECONDS` (90), `DEFECT_RATE` (0.03), `IMAGE_DAILY_CAP` (150), `IMAGE_REAL_RESERVE` (30 of the cap kept for real letters; synthetic real-image draws fall back to the pool), `WS_IMAGE_BUFFER_MB` (0), `POOL_SIZE` (200) |
| logistics | `SLEIGH_GROUNDED` (false), `SLEIGH_INTERVAL_MIN` (10), `SLEIGH_CAPACITY` (40), `FLIGHT_MINUTES` (5/8/15) |
| elf-writer | `RATE_PER_MIN` (20), `DAILY_PROFILE` (on), `BURST` (off \| school-is-out \| christmas-eve), `NAUGHTY_RATIO` (0.05), `CLIENT_ERRORS` (0.02), `REAL_IMAGE_RATIO` (0.01) |
| all | `POSTGRES_MAX_POOL_SIZE` (10), `DEADLINE_MIN` (45), `OTEL_SAMPLING_RATIO` (1) |

## OpenTelemetry gateway: SLIs (Azure Monitor Workspace) and Dynatrace

Every service exports OTLP once; the collector `otel-gateway` (stage `gateway`, `infra/otel-gateway.bicep`) decides where
it goes. Its configuration is two files in the repo, handed to the collector unchanged:

- [`infra/otel/gateway.yaml`](infra/otel/gateway.yaml) — metrics → Azure Monitor Workspace through native OTLP ingestion
  (Entra auth with `id-santa-factory`). This is what makes `gifts_delivered_total` available to Azure Monitor SLIs: SLIs read
  metrics only from an Azure Monitor Workspace, never from Application Insights or platform metrics.
- [`infra/otel/gateway-dynatrace.yaml`](infra/otel/gateway-dynatrace.yaml) — merged on top when a Dynatrace endpoint is given:
  traces, logs and metrics to Dynatrace, with `cumulativetodelta` on that branch only (Prometheus wants cumulative, Dynatrace
  wants delta).

Application Insights stays in-process in every app (metrics, Live Metrics, application map): the gateway can die without the
demo going blind.

```bash
# 1. Azure Monitor Workspace → Overview: the metrics ingestion endpoint gives DCE + DCR immutable id; the stream is the
#    default DCR's Microsoft-OtelMetrics (check: az monitor data-collection rule show --ids <dcr> --query dataFlows[].streams)
AMW_URL='https://<dce>.<region>.ingest.monitor.azure.com/dataCollectionRules/<immutable-id>/streams/Microsoft-OtelMetrics/otlp/v1/metrics'
# 2. (optional) Dynatrace platform token (dt0s16…): openpipeline:traces:ingest, openpipeline:metrics:ingest, openpipeline:logs:ingest
pbpaste | tr -d '[:space:]' > ~/.dt-token && chmod 600 ~/.dt-token && export DT_API_TOKEN_FILE=~/.dt-token   # or DT_API_TOKEN
# 3. the gateway, then point the apps at it (deploy.sh detects the gateway and sets OTEL_EXPORTER_OTLP_ENDPOINT)
tools/deploy.sh -s gateway --amw-metrics-endpoint "$AMW_URL" --amw-dcr-id <dcr-resource-id> \
  [--dynatrace-endpoint https://<environment-id>.live.dynatrace.com/api/v2/otlp]   # live., not apps.
tools/deploy.sh -s apps --skip-build
```

Check: AMW → Prometheus explorer → `gifts_delivered_total` within ~2 min; then the service group's **Create SLI** wizard
lists the factory's metrics.

Alternative without an own collector: the Container Apps managed OpenTelemetry agent (`tools/deploy.sh -s core
--managed-otel-agent --dynatrace-endpoint …`, then `-s apps`). It fans out to Dynatrace from the environment itself, but
cannot deliver metrics to Application Insights or authenticate to an Azure Monitor Workspace, so it does not replace the
gateway for SLIs. `OTEL_EXPORTER_DYNATRACE=true` + `DT_OTLP_ENDPOINT`/`DT_API_TOKEN` is the older in-process path for local runs.

## Running cost

At the defaults (20 synthetic letters/min, every letter read by the model, full traces) the factory costs roughly
30 USD a day: the chat model (~13), Postgres D2s_v3 (~4.5), Container Apps (~4), Log Analytics (3–8, capped at 3 GB/day),
image generation (~2, capped at 150/day). Between demo days, turn it down without redeploying:

```bash
az containerapp update -g rg-santa-factory -n elf-writer  --set-env-vars RATE_PER_MIN=3
az containerapp update -g rg-santa-factory -n elf-reader  --set-env-vars ER_SYNTHETIC_MODEL_RATIO=0.1
az containerapp update -g rg-santa-factory -n elf-writer  --set-env-vars REAL_IMAGE_RATIO=0.002
for a in letters-web letters-api elf-reader workshop logistics elf-writer; do
  az containerapp update -g rg-santa-factory -n $a --set-env-vars OTEL_SAMPLING_RATIO=0.2; done
```

Turn the rate back to 20 at least 24 h before deploying the health model (dynamic thresholds learn from history) and for
recording. What was actually billed: Cost analysis on `rg-santa-factory`, or
`Usage | where IsBillable | summarize GB=sum(Quantity)/1024 by DataType` in the workspace for the telemetry share.

## Telemetry

- One OpenTelemetry setup for every service (`AddFactoryTelemetry`): Azure Monitor distro when
  `APPLICATIONINSIGHTS_CONNECTION_STRING` is set, OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.
- Resource: `service.name` (= Container App name = health model entity), `service.namespace=santa-factory`,
  `service.version` = Container Apps revision, `deployment.environment=demo`.
- Queue consumers link to the producer span, so queue wait shows as a gap.
- Business metrics on meter `Factory`: letters received / naughty, gifts painted by source, image budget used / cap,
  elves busy, throughput, defect rate, sleigh dispatches / load factor / departure delay, gifts delivered (on time),
  time to delivery, OpenAI requests by status code.
- Privacy: only `letter.id`, `letter.region`, `letter.synthetic` go into telemetry. Letter text and names are never logged.

## Sleigh cam

While a letter is in flight, `/track/{id}` shows a "live" picture from the sleigh's front rail: a looping clip per region
(`src/LettersWeb/wwwroot/video/sleigh-cam-<region>.mp4` + `.webp` poster), the child's gift composited into the sack and a
HUD driven by the real flight data (departure, ETA, sleigh id). Everyone watching sees the same moment of the clip. The clips
were generated once with a text-to-video model (no video model runs in the pipeline); to add variants, drop another
`.mp4`/`.webp` pair into the folder and list it under the region in `wwwroot/js/sleigh-cam.js` — the page picks one at random.

On Azure the clips are served by Blob Storage, not by the container: `tools/deploy.sh -s apps` uploads the folder to
`gifts/video` (public blob, one-year cache) and sets `MEDIA_BASE_URL` on letters-web. Locally (`MEDIA_BASE_URL` unset) they
come from `wwwroot` as `/video/…`.

## Data and privacy

Only an optional first name and the country are stored with a letter; letters older than 30 days are purged.
The gallery shows the gift, the first name (or "someone") and the country. Synthetic letters written by
`elf-writer` carry a small "elf-written" badge.

`data/letters-pool.json` and `data/pool-gifts.json` are a templated bootstrap (`tools/gen-pools-offline.py`);
`tools/gen-letter-pool.ps1` and `tools/gen-image-pool.ps1` regenerate them with the models.
