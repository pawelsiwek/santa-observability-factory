# CLAUDE.md — Santa Observable Factory

Read `HANDOFF.md` first; it is the spec. This file is how to work in this repo.

## Working agreement
- Build the defaults in HANDOFF §14 and mark deviations with `// TODO(decision): …`. Do not stop to ask unless a step is irreversible (deleting Azure resources, rotating identities) — then stop and report.
- One milestone per PR-sized change (HANDOFF §13). Keep the app runnable after every commit: `dotnet build`, `dotnet test`, `docker compose up` must pass.
- Never commit secrets. Managed identity everywhere on Azure; locally use `az login` + `DefaultAzureCredential`. Config via env vars with the exact names in HANDOFF §3.
- Never log `letter_text` or `child_name`. Telemetry attributes: `letter.id`, `letter.region`, `letter.synthetic` only.
- Service names are frozen: `letters-web`, `letters-api`, `elf-reader`, `workshop`, `logistics`, `elf-writer`.

## Stack
- .NET 10, C# 14, nullable + implicit usings on, `TreatWarningsAsErrors` on.
- ASP.NET Core minimal API (letters-api), Razor Pages (letters-web), `BackgroundService` workers.
- Data: Npgsql + Dapper (no EF). Migrations: plain SQL files in `src/Factory.Shared/Db/Migrations`, applied by `Factory.Shared.Db.Migrator` on startup (idempotent).
- Messaging: `Azure.Messaging.ServiceBus` processors, `MaxConcurrentCalls = ELF_COUNT` in workshop, 4 elsewhere, `AutoCompleteMessages = false`.
- AI: `Azure.AI.OpenAI` with `DefaultAzureCredential`; structured outputs (JSON schema) for elf-reader; `ImageGenerationOptions` size 1024×1024, quality low for workshop.
- Telemetry: `Azure.Monitor.OpenTelemetry.AspNetCore` via `builder.Services.AddFactoryTelemetry("<service>")` in `Factory.Shared`. Meter name `Factory`.
- Infra: Bicep only, `az deployment group create`. No Terraform, no azd.
- Tests: xUnit; unit tests for the state machine, budget counter, timetable and letter validation; one integration test that runs the pipeline against the Service Bus emulator + Postgres container.

## Conventions
- Folder per service under `src/`, project name = PascalCase of the service (`LettersApi`), container image = service name.
- Each service: `Program.cs` (composition), `Endpoints/` or `Workers/`, `Options.cs` bound from env, `/healthz` + `/readyz`.
- Chaos knobs are ordinary options with healthy defaults; they must never change behaviour unless set.
- Frontend: Razor Pages, one `_Layout.cshtml` with the sweater shell (Fair Isle band, nav, lights, snow, footer), CSS in `wwwroot/css/sweater.css` using the tokens from HANDOFF §9, no CSS framework, no bundler. JS in `wwwroot/js/*.js`, plain ES modules, no framework.
- Commit messages: imperative, prefixed with the area (`workshop: add budget gate`, `infra: add health model module`).

## Commands
```
dotnet build && dotnet test
docker compose up --build            # local pipeline on emulators
pwsh tools/deploy.ps1 -Stage core    # core | messaging | data | ai | apps | observability | agent | all
pwsh tools/chaos.ps1 -Scenario F1 -Action inject
pwsh tools/chaos.ps1 -Scenario F1 -Action revert
```

## Definition of done for a milestone
Build and tests green, `docker compose up` shows a letter going `received → delivered`, README updated if a command changed, no new warnings, acceptance criteria touched by the milestone re-checked (HANDOFF §12).
