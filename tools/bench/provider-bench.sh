#!/usr/bin/env bash
# Did moving the Talks + Registrations bounded context to EF Core change throughput or latency?
#
# The two endpoints that lean hardest on the moved queries:
#   /Admin  dashboard: the capacity query plus the EF6-owned revenue roll-up
#   /Talks  admin talk list: the capacity query plus the talk list, both moved
#
# Providers ALTERNATE between repeats, each requiring a stack restart, so neither one gets all the warm runs. Comparing
# a block of A against a block of B is what produced a physically impossible result in Phase 6; see docs/06-results.md.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/tools/bench/results"; mkdir -p "$OUT"
DURATION="${DURATION:-15}"; WARMUP="${WARMUP:-5}"; REPEATS="${REPEATS:-3}"; CONNS="${CONNS:-8}"
GATEWAY=http://localhost:5000
PATHS=("/Admin?format=json" "/Talks?format=json")

cookie_for() {
  local jar; jar=$(mktemp)
  curl -fsS -c "$jar" -b "$jar" -o /dev/null --data "Email=admin@confreg.example&Password=ConfReg-Demo-1!" "$1/Account/Login"
  sed 's/^#HttpOnly_//' "$jar" | awk 'NF && $1 !~ /^#/ {printf "%s=%s; ", $6, $7}'
}

: > "$OUT/provider-bench.txt"
echo "duration=${DURATION}s warmup=${WARMUP}s repeats=$REPEATS connections=$CONNS (providers alternate per repeat)" | tee -a "$OUT/provider-bench.txt"

for run in $(seq 1 "$REPEATS"); do
  for provider in EfCore Ef6; do
    DATA_PROVIDER="$provider" CONFIG=Release "$ROOT/tools/linux/host-stack.sh" >/dev/null
    cookie="$(cookie_for $GATEWAY)"
    for p in "${PATHS[@]}"; do
      url="$GATEWAY$p"
      code=$(curl -s -o /dev/null -w '%{http_code}' -H "Cookie: $cookie" "$url")
      [ "$code" = "200" ] || { echo "FAIL $provider $p: HTTP $code" | tee -a "$OUT/provider-bench.txt"; continue; }
      wrk -t2 -c"$CONNS" -d"${WARMUP}s" -H "Cookie: $cookie" "$url" >/dev/null 2>&1 || true
      line=$(wrk -t2 -c"$CONNS" -d"${DURATION}s" -H "Cookie: $cookie" -s "$ROOT/tools/bench/wrk-report.lua" "$url" 2>/dev/null | grep '^RESULT')
      case "$line" in *"non200=0"*) ;; *) echo "FAIL $provider $p run $run: non-200 -> $line" | tee -a "$OUT/provider-bench.txt"; continue;; esac
      printf '%-8s %-26s run=%d %s\n' "$provider" "$p" "$run" "$line" | tee -a "$OUT/provider-bench.txt"
    done
  done
done
echo "results: $OUT/provider-bench.txt"
