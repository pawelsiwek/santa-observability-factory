# Custom instructions for the Observability Agent

Paste the block below into **Observability Agent → Operations → Add custom instructions** (limit 8,192 characters).
It describes topology the telemetry alone does not show. Keep it free of hints about the chaos scenarios.

```text
System: "Santa Observable Factory", one Application Insights resource (appi-santa-factory), six Container Apps in
rg-santa-factory: letters-web, letters-api, elf-reader, workshop, logistics, elf-writer.

Pipeline (upstream → downstream):
letters-web → letters-api → Service Bus topic "letters" (subscription elf-reader) → elf-reader (Azure OpenAI chat)
→ queues "gift-specs" / "gift-specs-priority" → workshop (Azure OpenAI image model, Blob Storage container "gifts",
daily image budget in Postgres) → queue "finished-goods" → logistics (Postgres, sleigh timetable).
elf-writer generates synthetic letters through letters-api; it is load, not a customer.
All services share one PostgreSQL flexible server (B1ms, max_connections 50) and one managed identity.

Correlation:
- A growing backlog on a queue or subscription is a symptom of the consumer downstream of it, not of the producer:
  "letters"/elf-reader backlog → elf-reader; "gift-specs" backlog → workshop; "finished-goods" backlog → logistics.
- Azure OpenAI client errors (429), workshop restarts, gift-specs backlog and Blob latency/availability alerts that
  start together belong to one workshop incident.
- Postgres active connection and failed connection alerts plus restarts or errors in several services at once are one
  database incident, not separate service incidents.
- Container Apps CPU alerts on elf-writer alone are expected load and need no issue.

Always create an issue for: any Container App with zero replicas (sf-*-replicas), Postgres down (sf-pg-alive),
dead-lettered messages (sf-sb-deadlettered), Azure OpenAI client errors (sf-ai-client-errors).

Business priority: letters from real children (letter.synthetic = false) and on-time delivery before the
24 December sleigh departures matter most; synthetic traffic is lower priority.
