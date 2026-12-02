---
name: voice-ai
description: "Voice - speech-to-text (Whisper), text-to-speech, VAD, endpointing, latency and voice assistants. Use for audio features."
---

# voice-ai

Essentials:
- When debugging, separate audio, transcription and interpretation problems.
- Calibrate VAD/endpointing; measure WER/CER in the real language and accent.
- Measure end-to-end latency per stage (capture, ASR, LLM, TTS).
- Paid TTS (e.g. ElevenLabs) only with an approved budget.
