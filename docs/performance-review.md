# Local runtime performance review

## Method

Measurements were made on 2026-08-08 against the already running local runtime:

- Mac: Apple M4 Pro, Metal backend;
- model: `Qwen_Qwen3.5-4B-Q4_K_M.gguf` (runtime reports 4.326B parameters, 3,002,058,752-byte GGUF);
- endpoint: `http://127.0.0.1:8081/v1/chat/completions` only;
- server configuration observed: context 8192, `n_parallel=4` selected automatically by llama.cpp;
- request: one non-streaming chat completion, temperature 0, up to 96 completion tokens.

The repeatable command is:

```bash
scripts/benchmark-local-runtime.sh
```

It intentionally rejects non-loopback URLs. It reports wall time from `curl`, model timings returned by llama.cpp, and process RSS/CPU snapshots from macOS `ps`.

## Result

| Measure | Observed value |
| --- | ---: |
| `llama-server` RSS before 3-run benchmark (`ps`) | 3,827,920 KiB (about 3.65 GiB) |
| `llama-server` RSS after 3-run benchmark (`ps`) | 4,043,808 KiB (about 3.86 GiB) |
| Prompt processing | 305 ms for 38 tokens (124.5 tokens/s) |
| Generation | 2,180 ms for 96 tokens (44.0 tokens/s) |
| 3-run wall-time mean (96-token cap) | 2.342 s |
| Per-run wall time (96-token cap) | 2.435 s, 2.302 s, 2.289 s |
| Warm 3-token requests | 0.096 s and 0.093 s |

The first warm-up request took 0.523 s. Because this API call is non-streaming, `curl`’s first-byte time is the completed-response time; it is not a separate time-to-first-token measure. RSS includes server caches, so compare repeated runs on an otherwise idle Mac rather than treating the before/after values as a strict memory leak test.

`ps` showed a 7.9% lifetime-average CPU figure, while `top` showed 0% CPU during snapshots. These are not contradictory: llama.cpp used Metal on this Apple Silicon Mac, so macOS process CPU does not measure GPU utilization. The RSS values and llama.cpp timing fields are the useful resource signals here.

## Safe optimization applied

Both launch scripts now default to `--parallel 1` through `SMALL_YUKI_PARALLEL_REQUESTS`. The application’s model work is deliberately queued, so automatic parallel slots (4 in the measured launch) reserve unnecessary KV-cache capacity for the normal one-user case. This lowers memory pressure without changing model weights or data.

The original 8192-token context stays unchanged. Tune only when needed:

```bash
SMALL_YUKI_CONTEXT_SIZE=4096 SMALL_YUKI_PARALLEL_REQUESTS=1 scripts/start-llama.sh
```

Use a larger context or parallel value only after rerunning the benchmark on the target Mac. More parallel slots trade RAM for concurrent generation; they do not make one queued request faster.

## Control and test-host baseline

After the feature-folder and UI-kit refactor, `dotnet test SmallYuki.slnx --no-restore -v:q` passed **57/57**. A separate `/usr/bin/time -l` measurement of that test-host run was **1.34 s** with a **119 MiB** peak memory footprint. This is only a regression baseline for the .NET test process; it must not be compared with the loaded-model RSS above.

## Bottlenecks and next measurements

1. **Generation is the dominant latency**: 96 generated tokens consumed about 2.18 seconds. Keep short-task responses capped; summary/extraction prompts should request only the needed output.
2. **Model memory is the dominant footprint**: after the model is loaded it accounts for multiple GiB. Do not start a second `llama-server` for MCP, ACP, and the UI; all must share `127.0.0.1:8081`.
3. **Need a long-session baseline later**: re-run the benchmark with 4K and 8K prompts before changing the default context. This review did not claim a synthetic throughput improvement without that measurement.
