# Debugging and root cause
1. Reproduce with the smallest step; note environment and version.
2. Read the whole error and the first stack frame in your own code.
3. Hypotheses from cheapest to most expensive; discard each with evidence.
4. git bisect when a known good version exists.
5. Intermittent: suspect timing, order, shared state, an external resource.
6. Fix the cause, not the symptom; a test that fails before and passes after.
7. 3 hypotheses with no progress: stop, summarize what was ruled out and change strategy.
