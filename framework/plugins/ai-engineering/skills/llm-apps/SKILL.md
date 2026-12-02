---
name: llm-apps
description: "LLM applications - prompt and context engineering, structured outputs, tool and function calling, MCP, model routing, prompt caching, streaming, latency, cost and observability. Use when creating or changing an LLM feature."
---

# llm-apps

Essentials:
- Define the task, input, output (validated schema) and what to do when the model errs.
- Minimal, relevant context; stable part first (prompt cache), variable part last.
- External content delimited and treated as data, never as instructions.
- Route by complexity: fast model to classify/extract, capable model for hard reasoning; use aliases.
- Measure quality, latency (TTFT) and cost per call before and after.

References (open only what you need):
- [prompting context](references/prompting-context.md)
- [tools structured mcp](references/tools-structured-mcp.md)
- [cost latency](references/cost-latency.md)
