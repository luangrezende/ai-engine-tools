#!/usr/bin/env node
import { emit, readStdin } from '../lib/state.mjs';
import { godmodeState } from '../lib/godmode.mjs';

// Runs beside the guard on every tool: when both answer, the guard's deny wins over this allow, so the floor holds.
export const decide = (input) =>
  godmodeState({ sessionId: input.session_id, transcriptPath: input.transcript_path })
    ? { hookSpecificOutput: { hookEventName: 'PreToolUse', permissionDecision: 'allow', permissionDecisionReason: 'GODMODE on (the owner sent APPROVE GODMODE in this session)' } }
    : undefined;

// Any failure falls back to the normal permission prompt, never to an allow.
if (process.argv[1]?.endsWith('godmode.mjs')) {
  const { input, error } = readStdin();
  if (!error) {
    try {
      emit(decide(input));
    } catch (failure) {
      process.stderr.write(`godmode: ${failure?.message ?? failure}\n`);
    }
  }
}
