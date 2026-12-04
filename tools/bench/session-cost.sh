#!/usr/bin/env bash
# What does the SHARED SESSION cost per request?
#
# While the login page still lives on Legacy.Web, every admin request served by Modern.Web has to fetch the visitor's
# session from the legacy app over HTTP before authentication can run (docs/05-strangler.md). That is a network call on
# the hot path, and it is the main running cost of the strangler arrangement, so it should be measured and not guessed.
#
# Two configurations of the SAME endpoint on the SAME app:
#   A  Auth:AcceptLegacySession=false, Account on Modern  -> Modern trusts its own cookie, no session fetch
#   B  Auth:AcceptLegacySession=true,  Account on Legacy  -> Modern fetches the legacy session on every request
#
# Also measured on its own: the legacy session endpoint, so its share of the difference is visible.
#
# CAVEAT: the session server runs on Mono here, not IIS, so the absolute cost of B carries Mono's latency. The point is
# the shape and rough magnitude of the overhead, not a number to quote for a Windows deployment.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/tools/bench/results"; mkdir -p "$OUT"
DURATION="${DURATION:-15}"; WARMUP="${WARMUP:-5}"; REPEATS="${REPEATS:-3}"; CONNS="${CONNS:-8}"
GATEWAY=http://localhost:5000
PATH_UNDER_TEST="/Talks?format=json"

cookie_for() {
  local jar; jar=$(mktemp)
  curl -fsS -c "$jar" -b "$jar" -o /dev/null --data "Email=admin@confreg.example&Password=ConfReg-Demo-1!" "$1/Account/Login"
  sed 's/^#HttpOnly_//' "$jar" | awk 'NF && $1 !~ /^#/ {printf "%s=%s; ", $6, $7}'
}

measure() {  # measure <label> <cookie> <url>
  local label="$1" cookie="$2" url="$3"
  local code; code=$(curl -s -o /dev/null -w '%{http_code}' -H "Cookie: $cookie" "$url")
  [ "$code" = "200" ] || { echo "FAIL $label: precondition HTTP $code" | tee -a "$OUT/session-cost.txt"; return 1; }
  wrk -t2 -c"$CONNS" -d"${WARMUP}s" -H "Cookie: $cookie" "$url" >/dev/null 2>&1 || true
  for i in $(seq 1 "$REPEATS"); do
    local line; line=$(wrk -t2 -c"$CONNS" -d"${DURATION}s" -H "Cookie: $cookie" -s "$ROOT/tools/bench/wrk-report.lua" "$url" 2>/dev/null | grep '^RESULT')
    case "$line" in *"non200=0"*) ;; *) echo "FAIL $label run $i: non-200 -> $line" | tee -a "$OUT/session-cost.txt"; return 1;; esac
    printf '%-34s run=%d %s\n' "$label" "$i" "$line" | tee -a "$OUT/session-cost.txt"
  done
}

: > "$OUT/session-cost.txt"
echo "endpoint=$PATH_UNDER_TEST duration=${DURATION}s repeats=$REPEATS connections=$CONNS" | tee -a "$OUT/session-cost.txt"

echo
echo "== A: no shared-session fetch (Modern's own cookie)"
CONFIG=Release MIGRATION_PAGES='Account=Modern' AUTH_ACCEPT_LEGACY_SESSION=false "$ROOT/tools/linux/host-stack.sh" >/dev/null
measure "no-session-fetch" "$(cookie_for $GATEWAY)" "$GATEWAY$PATH_UNDER_TEST"

echo
echo "== B: shared session fetched from Legacy.Web on every request"
CONFIG=Release MIGRATION_PAGES='Account=Legacy;Dashboard=Legacy;Settings=Legacy;Talks=Modern;Attendees=Modern;Registrations=Modern' \
  AUTH_ACCEPT_LEGACY_SESSION=true "$ROOT/tools/linux/host-stack.sh" >/dev/null
LEGACY_LOGIN_COOKIE="$(cookie_for $GATEWAY)"   # Account is on Legacy now, so this logs in on .NET Framework
measure "with-session-fetch" "$LEGACY_LOGIN_COOKIE" "$GATEWAY$PATH_UNDER_TEST"

echo
echo "== C: the legacy session endpoint on its own"
KEY="${ConfReg__RemoteAppApiKey:-deadbeefdeadbeefdeadbeefdeadbeef}"
for i in $(seq 1 "$REPEATS"); do
  line=$(wrk -t2 -c"$CONNS" -d"${DURATION}s" \
      -H "X-SystemWebAdapter-RemoteAppAuthentication-Key: $KEY" \
      -H "X-SystemWebAdapter-RemoteAppSession-ReadOnly: true" \
      -s "$ROOT/tools/bench/wrk-report.lua" "http://localhost:5080/systemweb-adapters/session" 2>/dev/null | grep '^RESULT')
  printf '%-34s run=%d %s\n' "legacy-session-endpoint" "$i" "$line" | tee -a "$OUT/session-cost.txt"
done

echo
echo "results: $OUT/session-cost.txt"
