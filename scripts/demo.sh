#!/usr/bin/env bash
# End-to-end demo on the containerised stack:
#   1. start everything (PostgreSQL, Redis, mock providers, API, Worker, Admin)
#   2. the API seeds "Demo Tenant" with an API key and accounts for both mock providers
#   3. create a payment through MockPay A
#   4. wait for the provider's signed callback to settle it
#   5. show the payment through the tenant API and through the read-only support API
#
# Usage: cp .env.example .env   (once; adjust values)   then   ./scripts/demo.sh
# Options (environment): ENV_FILE (default .env), SKIP_UP=1 to use an already running stack,
#                        PROVIDER (mockpay-a | mockpay-b), AMOUNT (default 150.00).
set -euo pipefail
cd "$(dirname "$0")/.."

ENV_FILE="${ENV_FILE:-.env}"
if [[ ! -f "$ENV_FILE" ]]; then
  echo "No $ENV_FILE found. Run: cp .env.example .env" >&2
  exit 1
fi
set -a
# shellcheck disable=SC1090
. "$ENV_FILE"
set +a

API="http://localhost:${API_PORT:-5062}"
ADMIN="http://localhost:${ADMIN_PORT:-5282}"
PROVIDER="${PROVIDER:-mockpay-a}"
AMOUNT="${AMOUNT:-150.00}"
REFERENCE="DEMO-$(date +%s)"

step() { printf '\n\033[1m== %s\033[0m\n' "$*"; }

if [[ "${SKIP_UP:-0}" != "1" ]]; then
  step "Starting the stack (docker compose --profile full up -d --build)"
  docker compose --env-file "$ENV_FILE" --profile full up -d --build
fi

step "Waiting for the API to be ready ($API/health/ready)"
for _ in $(seq 1 90); do
  if curl -fsS "$API/health/ready" >/dev/null 2>&1; then break; fi
  sleep 2
done
curl -fsS "$API/health/ready"; echo

step "Creating payment $REFERENCE ($AMOUNT THB via $PROVIDER)"
curl -fsS -X POST "$API/v1/payments" \
  -H "X-Api-Key: $DEMO_API_KEY" \
  -H "Idempotency-Key: $REFERENCE" \
  -H "Content-Type: application/json" \
  -d "{\"reference\":\"$REFERENCE\",\"amount\":$AMOUNT,\"currency\":\"THB\",\"provider\":\"$PROVIDER\"}"
echo

step "Waiting for the provider callback"
status=""
for _ in $(seq 1 30); do
  body="$(curl -fsS "$API/v1/payments/$REFERENCE" -H "X-Api-Key: $DEMO_API_KEY")"
  status="$(printf '%s' "$body" | sed -n 's/.*"status":"\([A-Za-z]*\)".*/\1/p')"
  printf '  status: %s\n' "$status"
  if [[ "$status" == "Succeeded" || "$status" == "Failed" || "$status" == "Expired" ]]; then break; fi
  sleep 1
done

step "Payment as the tenant sees it (GET /v1/payments/$REFERENCE)"
echo "$body"

if [[ -n "${DEMO_SUPPORT_KEY:-}" ]]; then
  step "Payment as the support assistant sees it (GET /support/v1/payments/$REFERENCE)"
  curl -fsS "$API/support/v1/payments/$REFERENCE" -H "X-Api-Key: $DEMO_SUPPORT_KEY"
  echo
fi

step "Done"
echo "Swagger UI : $API/swagger"
echo "Admin      : $ADMIN   (sign in with ADMIN_EMAIL / ADMIN_PASSWORD from $ENV_FILE)"
[[ "$status" == "Succeeded" ]]
