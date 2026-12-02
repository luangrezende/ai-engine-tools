---
name: ai-evaluation
description: "AI evaluation - test sets, rubrics, LLM as judge with reference, hallucination, quality regression and fine-tuning decisions. Use before switching a model or prompt."
---

# ai-evaluation

Essentials:
- Representative set with an independent reference; separate from the set used for tuning.
- Per-case and aggregate metrics; hallucination = a claim the source does not support.
- LLM judge only with a rubric, a reference and sampled human checks.
- Fine-tune only after prompt/RAG are exhausted and with enough data.
- Compare quality, cost, latency and resources together; new is not better by definition.
