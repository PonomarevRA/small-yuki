#!/usr/bin/env bash
set -euo pipefail

# Measures only the loopback llama-server. It does not send prompts to an external service.
API_URL="${SMALL_YUKI_BENCH_URL:-http://127.0.0.1:8081/v1/chat/completions}"
RUNS="${SMALL_YUKI_BENCH_RUNS:-3}"
MAX_TOKENS="${SMALL_YUKI_BENCH_MAX_TOKENS:-96}"
MODEL="${SMALL_YUKI_MODEL:-small-yuki-local}"

case "$API_URL" in
  http://127.0.0.1/*|http://127.0.0.1:*/*|http://localhost/*|http://localhost:*/*) ;;
  *) echo "SMALL_YUKI_BENCH_URL must use localhost or 127.0.0.1." >&2; exit 2 ;;
esac

if ! [[ "$RUNS" =~ ^[1-9][0-9]*$ && "$MAX_TOKENS" =~ ^[1-9][0-9]*$ ]]; then
  echo "SMALL_YUKI_BENCH_RUNS and SMALL_YUKI_BENCH_MAX_TOKENS must be positive integers." >&2
  exit 2
fi

SERVER_PID="$(lsof -nP -iTCP:8081 -sTCP:LISTEN -t | head -n 1 || true)"
if [[ -z "$SERVER_PID" ]]; then
  echo "No llama-server is listening on 127.0.0.1:8081. Start the application first." >&2
  exit 1
fi

RESULTS="$(mktemp -t small-yuki-benchmark.XXXXXX)"
trap 'rm -f "$RESULTS"' EXIT

echo "Small Yuki local benchmark"
echo "server_pid=$SERVER_PID runs=$RUNS max_tokens=$MAX_TOKENS"
ps -o pid=,rss=,%cpu=,command= -p "$SERVER_PID" | sed 's/^/before: /'

for run in $(seq 1 "$RUNS"); do
  result_file="$(mktemp -t small-yuki-response.XXXXXX)"
  seconds="$(curl --fail --silent --show-error --connect-timeout 2 --max-time 120 \
    --output "$result_file" --write-out '%{time_total}' \
    --header 'Content-Type: application/json' \
    --data "{\"model\":\"$MODEL\",\"temperature\":0,\"max_tokens\":$MAX_TOKENS,\"chat_template_kwargs\":{\"enable_thinking\":false},\"messages\":[{\"role\":\"user\",\"content\":\"Составь 12 кратких пунктов о локальной модели.\"}]}" \
    "$API_URL")"
  predicted="$(rg -o '"predicted_per_second":[0-9.]+' "$result_file" | head -n 1 | cut -d: -f2 || true)"
  printf '%s %s %s\n' "$run" "$seconds" "${predicted:-n/a}" | tee -a "$RESULTS"
  rm -f "$result_file"
done

echo "Average wall time (seconds):"
awk '{ total += $2 } END { printf "%.3f\n", total / NR }' "$RESULTS"
echo "Per-run: run wall_seconds predicted_tokens_per_second"
cat "$RESULTS"
ps -o pid=,rss=,%cpu=,command= -p "$SERVER_PID" | sed 's/^/after:  /'
echo "Note: on Apple Silicon, generation is mainly handled by Metal; ps CPU is not GPU utilization."
