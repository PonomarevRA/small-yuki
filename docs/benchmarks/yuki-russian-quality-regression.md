# Russian quality regression gate

Corpus `ru-synthetic-v1` contains only approved synthetic Russian fixtures. CI uses deterministic stub responses and gates schema, response structure, safe escalation, truncation signalling, repeated stability, and bounded host-side elapsed-time measurement.

This is not a semantic-completeness score or a live-model benchmark. Human review and separately approved local-model benchmark runs assess factual completeness, language quality, latency distribution, and model-version regressions.
