# Santa Observable Factory — handoff for Claude Code

Demo application for the Festive Tech Calendar 2026 session
**"Observability on Azure alone. In 2027, is that finally a statement rather than a question?"**
(pre-recorded video, airs Sunday 27 Dec 2026; recording planned 18–20 Dec; code freeze for the demo 14 Dec).

Children write a letter to Santa in free text on a public website. An elf (LLM) reads it and
works out the gift. The workshop (image model) paints the gift and stores the picture. Logistics
packs gifts on sleighs that depart on a timetable, fly to a region and deliver. Every stage is a
separate container with a queue in front of it, so the factory can be observed, modelled with an
Azure Monitor health model and repaired by Azure SRE Agent. A public gallery shows every gift
delivered and who it went to (first name + country only).

This document is the single source of truth for the first build. Where it says "default", build
the default and leave a `TODO(decision)` comment; do not stop to ask.

---

## 1. Goals and non-goals

**Goals**
1. A working pipeline on Azure Container Apps, deployable from scratch with Bicep + a few `az` commands.
2. End-to-end OpenTelemetry: one letter = one distributed trace across 5 services and 3 queues; custom business metrics.
3. Signals good enough for an Azure Monitor health model (platform metrics + KQL on Application Insights).
4. Six reproducible fault scenarios (`chaos.ps1`) that Azure SRE Agent can detect and, for most, remediate.
5. A kid-facing website in the "ugly Christmas sweater" look from the design canvas (see §9), with the gallery.
6. Cheap: target ≤ 110 EUR for December on a personal subscription; hard daily cap on image generation.

**Non-goals (for the demo build)**
- Accounts, logins, admin UI (admin actions are CLI/SQL).
- Multi-region, HA, DR.
- Real deliveries, e-mail, notifications.
- Mobile apps. (The site must work on a phone, that is all.)

---

## 2. Architecture

```
child / elf-writer ──HTTP──▶ letters-web ──HTTP──▶ letters-api ──▶ [topic: letters]
                                                                          │ sub: elf-reader
                                                                          ▼
                                                                     elf-reader ──(GPT-4o-mini)──▶ [queue: gift-specs]
                                                                                                        │
                                                                                                        ▼
                                                                                                    workshop ──(gpt-image-1)──▶ Blob Storage
                                                                                                        │
                                                                                                        ▼
                                                                                              [queue: finished-goods]
                                                                                                        │
                                                                                                        ▼
                                                                                                    logistics ──(timetable)──▶ sleigh_runs, delivered
PostgreSQL "factory" ◀── letters-api, elf-reader, workshop, logistics
OpenTelemetry ──▶ Application Insights (workspace-based) ◀── all services
```

- **Hosting:** one Azure Container Apps environment (Consumption), 6 container apps.
- **Messaging:** Azure Service Bus Standard. Topic `letters` with subscription `elf-reader`; queues `gift-specs` (synthetic letters), `gift-specs-priority` (real letters — a child never waits behind the load generator; the workshop keeps `PRIORITY_ELF_COUNT` elves for it), `finished-goods`. Dead-letter on all. Max delivery count 5.
- **Data:** PostgreSQL Flexible Server B1ms, database `factory`. Blob Storage (Standard LRS) container `gifts` (public read for blobs, listing off) and `letters-synthetic` (private).
- **AI:** Azure AI Foundry project with two deployments: `gpt-4o-mini` (elf-reader) and `gpt-image-1` (workshop). Both called with managed identity (Entra), no keys in config.
- **Observability:** Azure Monitor OpenTelemetry Distro for .NET → Application Insights. Platform metrics from Container Apps, Service Bus, Postgres, Storage, Azure OpenAI.
- **Identity:** one user-assigned managed identity `id-santa-factory` for all apps (demo simplicity). Roles: Service Bus Data Owner, Storage Blob Data Contributor, Cognitive Services OpenAI User, Postgres Entra admin-created role.

---

## 3. Services

All services: .NET 10, C#, one solution `SantaObservableFactory.sln`, one Dockerfile per service, one shared project `Factory.Shared` (contracts, telemetry setup, DB access, config). Each service exposes `/healthz` (liveness) and `/readyz` (readiness = DB + Service Bus reachable).

| Service | Type | In → Out | Responsibilities | Chaos knobs (env) |
| --- | --- | --- | --- | --- |
| `letters-web` | ASP.NET Core Razor Pages + vanilla JS | HTTP → `letters-api` | Pages: `/` write a letter, `/track/{id}`, `/gifts` gallery, `/ops` North Pole Ops. Server-rendered, small JS for polling status every 5 s. Cloudflare Turnstile widget on the form. | — |
| `letters-api` | ASP.NET Core minimal API | HTTP → topic `letters`, Postgres | `POST /api/letters` (validate, Turnstile verify, Content Safety check, rate limit per IP 5/min, insert `letters`, publish `LetterReceived`). `GET /api/letters/{id}`, `GET /api/gifts?region=&day=&page=`, `GET /api/ops/summary`, `GET /api/catalog` (not needed for free text; keep `/api/stats`). | `CHAOS_LATENCY_MS`, `CHAOS_ERROR_RATE` |
| `elf-reader` | Worker (hosted service) | sub `elf-reader` → queue `gift-specs` | Calls GPT-4o-mini with the letter text (prompt in `prompts/elf-reader.system.md`), gets structured JSON: `giftTitle`, `imagePrompt`, `niceScore` 0–1, `language`. Sets `nice` (score ≥ 0.4), writes `gift_title`, `gift_prompt`, status `read`. Publishes `GiftSpecReady`. Naughty → status `coal` and skips workshop (publishes to `finished-goods` with `coal=true`). | `ER_LATENCY_MS`, `ER_FAIL_RATE` |
| `workshop` | Worker with N concurrent "elf agents" | queue `gift-specs` → Blob + queue `finished-goods` | For real letters: checks daily budget (`daily_budget` table, cap `IMAGE_DAILY_CAP`), calls gpt-image-1 (size 1024×1024, quality low) with the template in `prompts/workshop-image.md`, uploads PNG to `gifts/{letterId}.png`, sets `image_url`, status `painted`. For synthetic letters (`synthetic=true`): picks an image from the cached pool (see §6), simulates `PRODUCTION_SECONDS` ± 30 %. Budget exhausted → leaves message on the queue with a 60 s backoff (status `waiting_budget`). | `ELF_COUNT` (synthetic lane concurrency, default 8), `PRIORITY_ELF_COUNT` (real-letter lane, default 2), `PRODUCTION_SECONDS` (synthetic, default 20 — 8 × 60/20 = 24 gifts/min per replica vs 20 letters/min), `DEFECT_RATE` (re-queue, default 0.03), `IMAGE_DAILY_CAP` (default 150), `WS_IMAGE_BUFFER_MB` (allocates per in-flight image — used for the OOM scenario, default 0) |
| `logistics` | Worker + timetable | queue `finished-goods` → Postgres | Holds a shelf per region (EU-North, EU-West, Americas). Sleigh departs every `SLEIGH_INTERVAL_MIN` (default 10) or when `SLEIGH_CAPACITY` (default 40) reached. Flight time per region (`FLIGHT_MINUTES`: 5/8/15). On landing: `delivered_at`, `on_time = delivered_at <= deadline_at`. Writes `sleigh_runs` and `letter_events`. | `SLEIGH_GROUNDED` (bool), `SLEIGH_INTERVAL_MIN`, `SLEIGH_CAPACITY`, `FLIGHT_MINUTES` |
| `elf-writer` | Worker (traffic generator) | → `letters-api` HTTP | See §6. Starts with the factory, seeds 24 h of history on first run. | `RATE_PER_MIN`, `DAILY_PROFILE`, `BURST`, `NAUGHTY_RATIO`, `CLIENT_ERRORS`, `REAL_IMAGE_RATIO` |

Naming rule: service name = Container App name = OTel `service.name` = health model entity name. Never diverge.

### Message contracts (JSON, `Factory.Shared/Contracts`)

Every message carries `letterId` (ULID string), `occurredAt` (UTC ISO), `synthetic` (bool). Service Bus propagates `traceparent` via `Diagnostic-Id` automatically.

- `LetterReceived { letterId, country, region, synthetic }` → topic `letters`
- `GiftSpecReady { letterId, giftTitle, imagePrompt, nice, synthetic }` → queue `gift-specs`
- `GoodsFinished { letterId, region, imageUrl, coal, synthetic }` → queue `finished-goods`

Consumers must be idempotent on `letterId` + target status (at-least-once delivery). A message that fails 5 times goes to DLQ — that is a deliberate, measurable symptom (fault F2).

---

## 4. Data model (PostgreSQL, schema `factory`)

```sql
create table letters (
  id              text primary key,            -- ULID
  child_name      text,                        -- first name only, optional, max 30 chars
  country         text not null,
  region          text not null,               -- EU-North | EU-West | Americas
  letter_text     text not null,               -- max 1000 chars; never logged in full
  language        text,
  nice            boolean,
  gift_title      text,
  gift_prompt     text,
  image_url       text,
  status          text not null,               -- see state machine
  synthetic       boolean not null default false,
  received_at     timestamptz not null,
  deadline_at     timestamptz not null,        -- received_at + DEADLINE_MIN (default 45)
  read_at         timestamptz,
  painted_at      timestamptz,
  packed_at       timestamptz,
  shipped_at      timestamptz,
  delivered_at    timestamptz,
  sleigh_run_id   text,
  on_time         boolean
);
create index on letters (status, received_at desc);
create index on letters (delivered_at desc) where delivered_at is not null;

create table letter_events (
  id          bigserial primary key,
  letter_id   text not null references letters(id),
  stage       text not null,                   -- received|read|painted|packed|shipped|delivered|coal|defect|waiting_budget
  detail      text,
  at          timestamptz not null default now()
);

create table sleigh_runs (
  id             text primary key,             -- SL-0001 ...
  region         text not null,
  scheduled_at   timestamptz not null,
  departed_at    timestamptz,
  landed_at      timestamptz,
  capacity       int not null,
  gifts          int not null default 0,
  status         text not null                 -- loading|boarding|in_flight|landed|grounded
);

create table daily_budget (
  day     date primary key,
  images  int not null default 0,
  cap     int not null
);
```

**Letter state machine** (`letters.status`, forward only):
`received → read → (painted | coal) → packed → shipped → delivered`
Side states: `backlog` is not a state (it is queue depth); `waiting_budget` is an event, status stays `read`.
`defect` re-queues the gift spec (counts in `defect_rate`).

**Privacy rules (hard):** store only first name (optional) and country. Never log `letter_text` or `child_name` at Information level; traces carry `letter.id`, `letter.region`, `letter.synthetic` only. Gallery shows `gift_title`, `child_name` (or "someone"), `country`, image. Letters older than 30 days are purged by a SQL job.

---

## 5. Telemetry

Use `Azure.Monitor.OpenTelemetry.AspNetCore` (`UseAzureMonitor()`) in every service with resource attributes: `service.name`, `service.namespace=santa-factory`, `service.version=<container app revision>`, `deployment.environment=demo`.

**Traces:** ASP.NET Core, HttpClient, Azure SDK (Service Bus, Blob, OpenAI via `Azure.AI.OpenAI` activity source), Npgsql. In queue consumers start a new Activity with a **link** to the producer span (not a child), so queue wait shows as a gap.

**Custom metrics** (`System.Diagnostics.Metrics`, meter `Factory`):

| Instrument | Type | Dimensions |
| --- | --- | --- |
| `letters_received_total` | counter | `country`, `synthetic` |
| `letters_naughty_total` | counter | — |
| `gifts_painted_total` | counter | `source` = `model` \| `pool` |
| `image_budget_used` / `image_budget_cap` | observable gauge | — |
| `elves_busy` | observable gauge | — |
| `production_throughput` | counter (gifts/min derived in KQL) | — |
| `defect_rate` | histogram 0/1 | — |
| `sleigh_dispatches_total` | counter | `region` |
| `sleigh_load_factor` | histogram | `region` |
| `sleigh_departure_delay_seconds` | histogram | `region` |
| `gifts_delivered_total` | counter | `region`, `on_time` (`yes` / `no` — strings, not booleans: the SLI wizard mis-serialises a `true` filter value) |
| `time_to_delivery_seconds` | histogram | `region` |
| `openai_requests_total` | counter | `deployment`, `status_code` |

**Logs:** structured `ILogger`, always with `LetterId`, `Stage`, `Region`. Warning on backorder/retry, Error on DLQ. No letter text.

**Dashboards:** `/ops` page reads from `letters-api` `/api/ops/summary` (DB queries), not from App Insights. Keep a `workbook/north-pole.json` Azure Workbook with: letters/min, queue depths, throughput, on-time %, OpenAI 429s, restarts per app.

---

## 6. Traffic generation (`elf-writer`)

- Runs as a Container App with min 1 replica. On first start seeds 24 h of history straight into the DB (letters, events, sleigh runs with backdated timestamps) so the gallery and `/ops` are not empty.
- Generates free-text letters from `data/letters-pool.json` (300 letters, 6 languages, generated once with GPT-4o-mini — include the generator script `tools/gen-letter-pool.ps1`). Marks them `synthetic=true`.
- Arrivals: Poisson with `RATE_PER_MIN` (default 20) × `DAILY_PROFILE` (sinusoid 0.4–1.6, peak 17:00–21:00 local).
- `BURST`: `off` | `school-is-out` (×5 for 3 min) | `christmas-eve` (×10 for 5 min). Settable at runtime via env update.
- `NAUGHTY_RATIO` 0.05, `CLIENT_ERRORS` 0.02 (empty letter, 2 000-char letter) to have 4xx distinct from 5xx.
- `REAL_IMAGE_RATIO` (default 0.01): fraction of synthetic letters that actually call gpt-image-1 so OpenAI metrics never flatline. Everything else draws from the **cached pool**: 200 PNGs generated once and stored in `letters-synthetic`; `tools/gen-image-pool.ps1` builds it (≈ 2–4 EUR one-off).
- Country → region map: PL/DE/NO/SE/FI/DK → EU-North; UK/FR/NL/ES/IT → EU-West; US/CA/BR/MX → Americas.

---

## 7. Health model, SLIs, alerts

**Service Group** `santa-factory` (tenant scope, `Microsoft.Relationships/serviceGroupMember` API `2023-09-01-preview`) with members: environment, 6 apps, Service Bus namespace, Postgres, Storage, AI Foundry account, App Insights.

**Health model** `hm-santa-factory` (`Microsoft.CloudHealth/healthmodels`, Bicep in `infra/observability.bicep`, deployed to a separate RG `rg-santa-observability`). Entities and signals:

| Entity | Signals |
| --- | --- |
| Letter Intake (`letters-web`, `letters-api`) | 5xx rate (KQL `AppRequests`), p95 latency, availability test (imported alert rule) |
| Elf Reader (`elf-reader`, GPT-4o-mini deployment) | DLQ count on sub `elf-reader`, dependency failure % to OpenAI, dependency p95 |
| Workshop (`workshop`, gpt-image-1 deployment, Storage) | `Restarts` (Container Apps metric), backlog per replica (KQL: `gift-specs` active messages ÷ replicas), OpenAI 429 ratio, budget used/cap |
| Logistics (`logistics`, Postgres) | failed connections (Postgres), `finished-goods` depth, `sleigh_departure_delay` p95, on-time ratio |
| Root `Santa Observable Factory` | rollup = worst child |

Thresholds (static unless noted): restarts > 3 / 10 min = Unhealthy; DLQ > 0 Degraded, > 20 Unhealthy; queue > 200 Degraded, > 1 000 Unhealthy; backlog/replica > 100 Degraded; 429 ratio > 20 % Degraded; on-time < 95 % Degraded, < 90 % Unhealthy; latency and queue depth use **dynamic** thresholds (daily rhythm). **Replica count is not a signal** — 0/1 is a normal state with scale-to-zero.

**SLIs** (preview; need metrics in an Azure Monitor Workspace — see Decision D1): `gift-on-time` 95 %/1 day, `letters-availability` 99.5 %, `sleigh-punctuality` 98 %. Fallback: the same measures as KQL signals.

**Alerts:** two rules on the health model (entity Degraded = Sev2, entity Unhealthy = Sev1), action group empty. Alert names without spaces (`sf-{entity}-{state}`) — SRE Agent matches titles and they arrive URL-encoded. Availability test alert (Sev2) on `GET /readyz` + `GET /api/stats`, 3 locations, every 5 min.

**SRE Agent:** `incidentManagementConfiguration.type: AzMonitor`, scope = `rg-santa-factory`. Response plan: Sev1–Sev2 in Review mode (propose, wait for approval); autonomous only for the "scale rule / capacity" class. Roles: Monitoring Contributor (subscription), Contributor on `rg-santa-factory`, Cognitive Services Contributor (to raise deployment capacity).

---

## 8. Fault injection (`tools/chaos.ps1 -Scenario F1..F6 -Action inject|revert`)

Each inject logs UTC time to `chaos.log` for the video clock overlay. One fault at a time, ≥ 20 min apart.

| # | Scenario | Inject | Expected evidence for the agent | Fix |
| --- | --- | --- | --- | --- |
| F1 | AI quota too small for the peak | `az cognitiveservices account deployment update` gpt-image-1 capacity → minimum; `BURST=christmas-eve`; `REAL_IMAGE_RATIO=0.2` | 429 in `AppDependencies`, retries, `gift-specs` grows, Workshop Degraded→Unhealthy, deployment capacity visible on the resource | raise capacity (agent can do it) |
| F2 | Bad revision → OOM kills | new workshop revision with `ELF_COUNT=50`, `WS_IMAGE_BUFFER_MB=64`, memory 0.25 Gi, 100 % traffic | `Restarts` climbing, `ContainerAppSystemLogs` OOMKilled/137, throughput → 0, errors start exactly at the revision | route traffic to previous revision, deactivate bad one |
| F3 | Config drift: storage network rule | remove the Container Apps outbound IP / VNet rule from the Storage account firewall | `workshop` 403 on blob upload, `gift-specs` grows, Activity Log `networkRuleSets` write by our account; Storage itself healthy | restore rule; agent shows who/when |
| F4 | Flaky elf-reader model (reserve) | `ER_LATENCY_MS=4000`, `ER_FAIL_RATE=0.3` | dependency failures on GPT-4o-mini, Intake p95 up (tracking shows "waiting for an elf") | revert env; narrative: RCA right, fix is ours (circuit breaker) |
| F5 | Business: daily image budget exhausted | `IMAGE_DAILY_CAP=10` | all infra green; `waiting_budget` events, backlog, on-time burning; agent finds no infra cause — that is the point | raise cap "with a comment from finance" |
| F6 | Fix that breaks (epilogue, optional) | after F1 workshop scales to 10 × pool 10 > Postgres `max_connections` 50 | `too many connections` in logistics/elf-reader, `active_connections` at max | `--max-replicas 4` or `Maximum Pool Size=4` |

---

## 9. Website: design and behaviour

Reference design: `design/*.dc.html` (four artboards exported from the design canvas) and `design/assets/`. Treat the markup as a visual reference, not as production HTML — re-implement in Razor Pages with a shared layout, but keep the look pixel-close.

**Look ("ugly Christmas sweater"):**
- Ground: red `#B3261E` with a CSS knit pattern: `repeating-linear-gradient(0deg, rgba(0,0,0,.10) 0 3px, transparent 3px 9px), repeating-linear-gradient(90deg, rgba(255,255,255,.06) 0 2px, transparent 2px 9px)`. No photo texture.
- Palette: green `#1F5B3A`, cream `#FFF6E5`, ink `#14213D`, gold `#F5C043`, mint `#5FD39A`, sky `#7FB2FF`, coral `#FF7A59`, dark red `#7A1A14`, Azure blue `#0078D4` (only in the brand mark).
- Type: headings **Pixelify Sans** 700, body **Nunito** 500/700/800 (Google Fonts). Headings get `text-shadow: 4px 4px 0 #1F5B3A`.
- Brand: "Santa **Observable** Factory" — "Observable" on an Azure-blue chip with ink border and 3 px hard shadow.
- Components: `.patch` (4 px cream border + 4 px green outline), cream cards with 4 px ink border and 6 px hard green shadow, candy-cane tab on cards, green knit tiles for stats/steps, Fair Isle pixel band (SVG pattern) at top and bottom, string of glowing lights under the nav, pixel sleigh with reindeer, 8-bit icons (`shape-rendering: crispEdges`).
- Animations (CSS only, respect `prefers-reduced-motion`): lights twinkle, pixel snow falls, sleigh flies across the hero, cards pop in, in-flight marker pulses, Ops: sleigh rides the route (`offset-path`), route dashes march, bars grow, elf tiles blink.
- Gift images: 1:1 tiles, `object-fit: cover`, 3 px ink border. Generated images come on a green studio backdrop `#1F5B3A` (see `prompts/workshop-image.md`).

**Pages / routes (letters-web):**

| Route | Design file | Content |
| --- | --- | --- |
| `/` | `Main.dc.html` | Hero + letter form (textarea ≤ 1 000 chars, first name optional, country select, "nice" checkbox, Turnstile), stats (letters today, in workshop, sleighs departed), hero illustration band, "How the factory works" (5 steps), "Fresh off the sleigh" (last 4 delivered) |
| `/track/{id}` | `Tracking.dc.html` | Timeline from `letter_events`, gift card with image, sleigh, deadline; polls every 5 s until `delivered` |
| `/gifts` | `Gallery.dc.html` | All delivered gifts grouped by sleigh run, newest first; filters region/day; search by gift title or first name; pagination 50 |
| `/ops` | `Ops.dc.html` | Flight scene (sleighs loading / in flight / returning), stage counters with bars, departure board (last 6 runs + next 2), workshop floor (elf agents busy, paint time p95, budget used/cap, retries) — all from `/api/ops/summary`, refreshed every 10 s |

Copy and UI language: English. Footer line: "A demo factory for the Festive Tech Calendar 2026 · runs on Azure · every gift is painted by AI".

**Guardrails on the public form (must ship in v1):** Cloudflare Turnstile, per-IP rate limit (5 letters/min, 50/day), Azure AI Content Safety on `letter_text` (block sexual/violence/self-harm/hate ≥ medium), prompt-injection hygiene in elf-reader (letter text is passed as user content inside delimiters, output is strict JSON schema), hard daily image cap, Azure budget alert at 50/80/100 EUR, blobs served only after upload succeeds. No cookies beyond Turnstile.

---

## 10. Infrastructure (Bicep, `infra/`)

Resource group `rg-santa-factory` (workload) and `rg-santa-observability` (health model, workbook). Region: `swedencentral` (default; D2 if health models / SRE Agent unavailable there on day one).

| Module | Resources |
| --- | --- |
| `core.bicep` | Log Analytics, Application Insights (workspace-based), Container Apps Environment, ACR Basic, user-assigned identity, role assignments |
| `messaging.bicep` | Service Bus Standard namespace, topic `letters` + subscription `elf-reader`, queues `gift-specs`, `finished-goods` (max delivery 5, lock 2 min) |
| `data.bicep` | Postgres Flexible B1ms 32 GB, database `factory`, firewall rule `allow-container-apps`, Entra auth; Storage account (LRS), containers `gifts` (blob public), `letters-synthetic` (private), network rules default Allow (F3 flips to Deny + rule) |
| `ai.bicep` | AI Foundry (AIServices) account + project, deployments `gpt-4o-mini` (GlobalStandard, 50K TPM) and `gpt-image-1` (capacity 2); Content Safety |
| `apps.bicep` | 6 Container Apps: 0.25 vCPU / 0.5 Gi, min 1 replica for factory services, 0 for elf-writer? **No — elf-writer min 1** (it is the load). Probes on `/healthz` `/readyz`. KEDA scaling on queue length for `workshop` (1–8) and `logistics` (1–3). All chaos env vars present with healthy defaults. |
| `observability.bicep` | Service Group + members, health model (entities, relationships, signal definitions), 2 alert rules, availability test, workbook; optional AMW + SLIs behind a parameter |
| `agent.bicep` | SRE Agent, AzMonitor incident config, managed resources = `rg-santa-factory`, role assignments |

`deploy.ps1` runs modules 1→7; module 6 only after 24 h of traffic (dynamic thresholds need history). `destroy.ps1` deletes both RGs.

Local dev: `docker compose` with Postgres, Azurite and the Service Bus emulator; AI calls go to Foundry (no local model). Optional: .NET Aspire AppHost for F5 debugging (Decision D3).

---

## 11. Repository layout

```
santa-observability-factory/
  README.md                  # what, why, architecture picture, how to run (public-facing, no private details)
  CLAUDE.md                  # conventions for Claude Code (provided)
  HANDOFF.md                 # this file
  SantaObservableFactory.sln
  src/
    Factory.Shared/          # contracts, telemetry, db, config, pool access
    LettersWeb/
    LettersApi/
    ElfReader/
    Workshop/
    Logistics/
    ElfWriter/
  prompts/
    elf-reader.system.md
    workshop-image.md
  infra/                     # Bicep modules + main.bicep + parameters
  tools/
    chaos.ps1
    gen-letter-pool.ps1
    gen-image-pool.ps1
    deploy.ps1, destroy.ps1
  data/
    letters-pool.json
  design/                    # reference artboards + assets (do not serve from here)
  workbook/north-pole.json
  tests/
    Factory.Tests/           # unit: state machine, budget, timetable; integration: pipeline on emulators
  .github/workflows/ci.yml  # build, test, docker build, push to ACR (deploy stays manual)
```

---

## 12. Acceptance criteria (demo-ready = all green)

1. `deploy.ps1` from an empty subscription to a running factory in < 30 min, no manual portal steps except SRE Agent connection.
2. A letter typed on `/` reaches `delivered` within `DEADLINE_MIN` in a healthy factory; `/track/{id}` shows every stage with timestamps; the gift appears in `/gifts` with the picture.
3. Application Map shows 5 services and 3 queues; one letter is one trace with links across queues; custom metrics visible in `AppMetrics`.
4. Health model: all entities Healthy under normal load for 2 h; each of F1, F2, F3, F5 turns the right entity Degraded/Unhealthy within 6 min and fires the alert.
5. SRE Agent opens an investigation for each fired alert and, for F1/F2/F3, proposes a remediation that fixes it when approved. F5 ends with "no infrastructure cause found".
6. 24 h run with `RATE_PER_MIN=20` costs < 4 EUR/day excluding the agent; image generation never exceeds `IMAGE_DAILY_CAP`.
7. Lighthouse on `/` ≥ 90 performance on mobile; page works at 390 px width; all animations stop under `prefers-reduced-motion`.
8. No `letter_text` or `child_name` in logs/traces (grep the Log Analytics export).

---

## 13. Milestones

| Date | Deliverable |
| --- | --- |
| 5 Dec | Solution skeleton, shared telemetry, contracts, local compose, `core`+`messaging`+`data`+`ai` Bicep deployed |
| 7 Dec | letters-api, elf-reader, workshop (pool mode), logistics end-to-end on Azure; elf-writer seeding + steady load |
| 9 Dec | letters-web all four pages in the sweater look; real image generation with cap; Turnstile + Content Safety |
| 10 Dec | OTel complete, workbook, availability test; traffic running 24/7 from here on |
| 12 Dec | Service Group, health model, alerts, SRE Agent connected; `chaos.ps1` F1–F5 rehearsed once with timings |
| 14 Dec | Code freeze for the demo; only fixes from rehearsal |

(8 Dec is blocked for the owner — plan no reviews that day.)

---

## 14. Decisions (defaults to build with)

- **D1 — SLIs via Azure Monitor Workspace:** default **no** for v1 (KQL signals instead). Keep `observability.bicep` parameter `enableSli=false` and an OTel Collector sidecar module stubbed for later.
- **D2 — Region:** `swedencentral`; verify health models + SRE Agent availability on day one, else `westeurope`.
- **D3 — .NET Aspire for local dev:** default **yes** for the AppHost only (dashboard + orchestration); deployment stays Bicep.
- **D4 — Frontend:** Razor Pages + vanilla JS (no SPA). Blazor rejected: unnecessary for 4 pages and worse for the availability test.
- **D5 — Public link in the video description:** yes, with Turnstile + caps; delete the deployment after 31 Dec.
- **D6 — Synthetic letters in the gallery:** shown, marked with a tiny "elf-written" badge, so the gallery is never empty.

---

## 15. Out of scope / later

Dynatrace is part of the demo now, not a later add-on: the otel-gateway collector (stage `gateway`, `infra/otel/gateway-dynatrace.yaml`) fans traces, logs and metrics out to Dynatrace next to the Azure Monitor Workspace, while Application Insights stays in-process. `OTEL_EXPORTER_DYNATRACE=true` remains only as the in-process path for local runs. Multi-language UI, accounts, admin UI, mobile apps: no.
