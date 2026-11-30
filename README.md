# PayBridge

[![CI](https://github.com/tawangno/paybridge/actions/workflows/ci.yml/badge.svg)](https://github.com/tawangno/paybridge/actions/workflows/ci.yml)

PayBridge is a multi-tenant payment gateway built on .NET 10. It sits between
merchant tenants and multiple payment providers. Each provider's wire protocol
(signatures, amount encoding, callbacks) lives in an isolated integration layer.
The platform handles idempotent payment and payout APIs, a payment state
machine, an append-only ledger, callback verification, background polling,
reconciliation and an admin console. Two simulated providers, MockPay A and
MockPay B, let the whole flow run locally without any real payment service.

## Projects

| Project | Role |
|---|---|
| `src/Gateway.Integration` | Provider protocols (signing, amounts, HTTP, callback verification). No project references. |
| `src/Platform.Core` | Entities, EF Core contexts (read-write / read-only), state machine, idempotency, ledger. |
| `src/Platform.Api` | Tenant API (`/v1/payments`, `/v1/payouts`) and provider callbacks (`/callbacks/{provider}`). |
| `src/MockProviders.Host` | Simulated MockPay A (form + SHA-256) and MockPay B (JSON + JCS/HMAC). |
| `src/Platform.Admin`, `src/Platform.Worker` | Admin console and background jobs (later phases). |

## Running locally

Prerequisites: .NET 10 SDK, Docker.

### 1. Start PostgreSQL and Redis

```bash
cp .env.example .env              # set your own local password
docker compose up -d              # postgres:16 + redis:7, both with healthchecks
```

### 2. Configure secrets (never committed)

Secrets live in `dotnet user-secrets`, not in `appsettings*.json`.

```bash
# Mock provider signing secrets (any random strings, at least 16 characters)
dotnet user-secrets set "MockProviders:MockPayA:Secret" "<random-a>" --project src/MockProviders.Host
dotnet user-secrets set "MockProviders:MockPayB:Secret" "<random-b>" --project src/MockProviders.Host

# API: database plus a demo tenant seeded on startup in Development
dotnet user-secrets set "ConnectionStrings:Postgres" "Host=localhost;Port=5432;Database=paybridge;Username=paybridge;Password=<from .env>" --project src/Platform.Api
dotnet user-secrets set "DevSeed:ApiKey" "pbk_dev_<random>" --project src/Platform.Api
dotnet user-secrets set "DevSeed:MockPayASecret" "<random-a>" --project src/Platform.Api   # same as the mock
dotnet user-secrets set "DevSeed:MockPayBSecret" "<random-b>" --project src/Platform.Api   # same as the mock
```

### 3. Run the mock providers and the API

```bash
dotnet run --project src/MockProviders.Host --launch-profile http   # http://localhost:5124/swagger
dotnet run --project src/Platform.Api --launch-profile http         # http://localhost:5062/swagger
```

In Development the API applies migrations on startup and seeds the demo tenant
(accounts for both mock providers, merchant id `M001`).

### Database migrations

Migrations live in `src/Platform.Core/Data/Migrations`.

```bash
# add a migration (no database needed)
dotnet ef migrations add <Name> --project src/Platform.Core --context AppDbContext --output-dir Data/Migrations

# apply to a database explicitly (Development also does this on startup)
PAYBRIDGE_DESIGN_CONNECTION="Host=localhost;Port=5432;Database=paybridge;Username=paybridge;Password=<pw>" \
  dotnet ef database update --project src/Platform.Core --context AppDbContext

# generate an idempotent SQL script for review or deployment
dotnet ef migrations script --idempotent --project src/Platform.Core --context AppDbContext -o migrate.sql
```

## API examples

```bash
export API=http://localhost:5062
export KEY=pbk_dev_<the DevSeed:ApiKey you set>

# Create a payment (Idempotency-Key is required)
curl -s -X POST "$API/v1/payments" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: $(uuidgen)" -H "Content-Type: application/json" \
  -d '{"reference":"ORDER-1001","amount":150.00,"currency":"THB","provider":"mockpay-a"}'
# 201 {"reference":"ORDER-1001","amount":150.00,"currency":"THB","provider":"mockpay-a","status":"Pending",...}

# About two seconds later the mock provider's signed callback has arrived
curl -s "$API/v1/payments/ORDER-1001" -H "X-Api-Key: $KEY"
# 200 {..."status":"Succeeded"...}

# Same Idempotency-Key + same body  -> the stored response is returned again
# Same Idempotency-Key + other body -> 422 (application/problem+json)

# A payout through MockPay B
curl -s -X POST "$API/v1/payouts" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: $(uuidgen)" -H "Content-Type: application/json" \
  -d '{"reference":"PAYOUT-2001","amount":20.50,"currency":"THB","provider":"mockpay-b"}'

# Development only: ask the mock to misbehave (timeout, malformed, accepted_incomplete, duplicate_callback)
curl -s -X POST "$API/v1/payments" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: $(uuidgen)" -H "Content-Type: application/json" \
  -d '{"reference":"ORDER-1002","amount":1.00,"currency":"THB","provider":"mockpay-b","providerOptions":{"simulate":"duplicate_callback"}}'
```

The tenant comes from the API key only; a `tenantId` in the body is ignored.
Errors are RFC 7807 `application/problem+json`.

## Tests

```bash
dotnet test        # unit + integration (integration tests start PostgreSQL with Testcontainers; Docker required)
python tools/test-vectors/generate.py --check   # signature vectors are up to date
```

## Documentation

- [ADR 0001 — Separate protocol layer](docs/adr/0001-separate-protocol-layer.md)
- [Benchmark](docs/benchmark.md)
- [ADR 0002 — LINQ vs SQL functions](docs/adr/0002-sql-function-vs-linq.md)

The benchmark dataset (1,000,000 payments) is loaded with `tools/seed` and measured with `tools/bench`;
see [docs/benchmark.md](docs/benchmark.md#reproduce).
