# Custom instructions for the Observability Agent

The instructions the agent uses live in `infra/observability-agent-instructions.txt` and are deployed by
`tools/deploy.sh -s oagent` (limit 8,192 characters). For a portal setup, paste that file's text into
**Observability Agent → Operations → Add custom instructions**.

They describe topology the telemetry alone does not show. Keep them free of hints about the chaos scenarios.
