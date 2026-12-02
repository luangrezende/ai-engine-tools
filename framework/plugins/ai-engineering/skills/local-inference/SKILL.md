---
name: local-inference
description: "Local inference - Ollama, llama.cpp, quantization, num_ctx, KV cache, VRAM, GPU, latency and model coexistence. Use when running or tuning a local model."
---

# local-inference

Essentials:
- Measure VRAM and TTFT before changing anything (nvidia-smi, server logs).
- Start with Q4_K_M/Q5_K_M quantization; compare quality on the same set.
- num_ctx at the minimum needed (KV cache grows linearly); flash attention where supported.
- Do not unload or swap a model another process loaded without approval.
- Set keep_alive to match usage to avoid costly reloads.
