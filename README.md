# PayBridge

[![CI](https://github.com/tawangno/paybridge/actions/workflows/ci.yml/badge.svg)](https://github.com/tawangno/paybridge/actions/workflows/ci.yml)

PayBridge is a multi-tenant payment gateway built on .NET 10. It sits between merchant tenants and
several payment providers. Tenants call one API with an idempotency key. PayBridge signs and sends the
request to the provider, verifies the provider's signed callback, moves the payment through a strict state
machine and writes an append-only ledger entry exactly once. It also tells the tenant through a signed
webhook. When callbacks go missing, background jobs recover the result: they poll for stuck payments,
expire abandoned ones and reconcile daily. An admin console manages tenants, provider credentials and
channels.

Two simulated providers, **MockPay A** and **MockPay B**, use deliberately different protocols, so the whole
system runs locally without any real payment service.

## Contents

- [Architecture](#architecture)
- [Features](#features)
- [Tech stack](#tech-stack)
- [Design decisions](#design-decisions)
- [Quick start (Docker, one command)](#quick-start)
- [API examples](#api-examples)
- [Admin console](#admin-console)
- [Observability and security](#observability-and-security)
- [Performance](#performance)
- [Testing strategy](#testing-strategy)
- [Known limitations](#known-limitations)
- [Running from source](#running-from-source)
- [Repository layout](#repository-layout)

## Architecture

```mermaid
flowchart LR
    tenant([Tenant backend])
    agent([AI support agent])
    operator([Operator])

    subgraph PayBridge
        api["Platform.Api<br/>/v1 · /callbacks · /support"]
        worker["Platform.Worker<br/>poller · expiry · reconciliation<br/>outbox dispatcher · dashboard refresh"]
        admin["Platform.Admin<br/>Blazor Server"]
        core["Platform.Core<br/>state machine · ledger · idempotency<br/>cache · read/write contexts"]
        gi["Gateway.Integration<br/>signing · amounts · HTTP · callback verify"]
    end

    pg[(PostgreSQL 16)]
    redis[(Redis 7)]

    subgraph Providers
        a[MockPay A<br/>JSON, sign in body<br/>sorted fields + SHA-256]
        b[MockPay B<br/>JSON, X-Signature header<br/>JCS + HMAC-SHA256]
    end

    tenant -- "X-Api-Key + Idempotency-Key" --> api
    agent -- "support key, read-only" --> api
    operator --> admin
    api --> core
    worker --> core
    admin --> core
    api --> gi
    worker --> gi
    gi --> a & b
    a & b -- "signed callbacks" --> api
    core -- "read-write / read-only" --> pg
    core -- "tenant config cache" --> redis
    worker -- "signed webhooks" --> tenant
```

A payment from request to webhook:

```mermaid
sequenceDiagram
    participant T as Tenant
    participant API as Platform.Api
    participant DB as PostgreSQL
    participant P as Provider (MockPay A/B)
    participant W as Platform.Worker

    T->>API: POST /v1/payments (X-Api-Key, Idempotency-Key)
    API->>DB: idempotency record + payment Created → Pending
    API->>P: signed create request (X-Correlation-Id)
    P-->>API: 200 + provider transaction id
    API-->>T: 201 Pending (stored for replays)
    P->>API: POST /callbacks/{provider} (signed)
    API->>DB: verify → Succeeded + ledger entry + outbox message (one transaction)
    W->>DB: claim outbox (FOR UPDATE SKIP LOCKED)
    W->>T: signed webhook (retry with backoff, 8 attempts)
    Note over W,P: no callback? the poller asks the provider by reference,<br/>Pending for too long and unknown to the provider → Expired
```

## Features

- **Two provider protocols behind one interface.** Both providers speak JSON but sign and encode it
  differently. MockPay A puts a `sign` field in the body (SHA-256 over the sorted fields plus the secret)
  and sends amounts as integer minor units. MockPay B signs a JCS (RFC 8785) canonical form with
  HMAC-SHA256 in an `X-Signature` header and sends amounts as two-decimal strings. Signatures are checked byte for byte against vectors
  generated independently in Python.
- **Idempotent API.** The same key with the same body returns the stored response byte for byte. The same
  key with a different body returns 422, and a key still in progress returns 409.
- **State machine and ledger.** `Created → Pending → Succeeded | Failed | Expired`. Final states never
  change. Concurrent callbacks are caught by the `xmin` row version. A unique index guarantees one ledger
  entry per payment.
- **Callback safety.** Every callback is logged (truncated). Bad signatures get 401, and duplicate or
  conflicting callbacks cannot change the data.
- **Recovery.** A poller asks the provider about payments and payouts stuck in `Pending`, by reference.
  An expiry job closes those the provider has never seen, and a daily reconciliation of payments and
  payouts records differences. A transactional outbox sends signed tenant webhooks with exponential
  backoff and marks them dead after 8 attempts. Work is claimed with `SKIP LOCKED`, so several workers can
  run side by side.
- **Cache and read/write split.** Tenant config and routing are cached in Redis (cache-aside, 10 min) with
  separate Redis connections per domain and invalidation after commit. When Redis is down, requests fall
  back to the database. All reads go through a read-only `DbContext`. A `consistency-check` CLI compares
  the cache with the database.
- **Admin console** (Blazor Server): ASP.NET Identity with the roles Admin, Operator and Viewer; tenants
  and API keys (shown once); provider credentials (secrets are never sent to the browser); a master–detail
  config editor with unsaved-change protection; per-provider channel toggles; payments/payouts with
  callback logs; a daily dashboard from a materialized view; an audit log with secrets masked; Thai and
  English.
- **Support API for an AI chat agent.** `GET /support/v1/payments/{reference}` and
  `GET /support/v1/payouts/{reference}` use their own read-only key type and return only fields that are
  safe to show. A tenant has at most one active support key per purpose: `manual` (issued on the Tenants
  page) and `aisupportchat` (issued and revoked by the bot on/off flow below).
- **AI support chat in the console** (with the separate AiSupportChat service). A floating chat window on
  every page lets staff ask about a tenant's payments; a *Bot settings* page turns the bot on and off per
  tenant and edits its allowed origins, widget embed code, signing secret, AI providers, prompts, cost cap
  and retention, and shows its conversations and usage. Admin calls AiSupportChat from the server only, so
  the browser's CSP is unchanged.
- **Operations.** Serilog JSON logs with correlation ids across services, health endpoints,
  OpenTelemetry metrics and traces, per-key rate limiting, security headers and a gitleaks secret scan in
  CI.

## Tech stack

.NET 10 / C# 14 · ASP.NET Core Minimal API + Swashbuckle · Blazor Server · EF Core 10 + Npgsql ·
PostgreSQL 16 · StackExchange.Redis / Redis 7 · Serilog · OpenTelemetry · xUnit, FluentAssertions, bUnit,
Testcontainers · Python 3.11 (test vectors only) · Docker Compose · GitHub Actions.

## Design decisions

- [ADR 0001: Separate the provider protocol layer from business logic](docs/adr/0001-separate-protocol-layer.md).
  `Gateway.Integration` has no project references, takes credentials per call and returns a
  `GatewayResult` that tells "accepted but incomplete" and "timeout" apart from failures. Neither of those
  two is ever retried as a new payment.
- [ADR 0002: LINQ first; SQL functions only for what LINQ cannot express](docs/adr/0002-sql-function-vs-linq.md),
  decided from `EXPLAIN ANALYZE` on a 1,000,000-payment dataset.
- Money is `decimal` end to end. Conversion to wire formats rejects more than two decimal places instead
  of rounding silently.
- The tenant always comes from the API key and never from a request body.
- Secrets (provider credentials, webhook secrets) are encrypted with ASP.NET Data Protection. API keys are
  stored only as SHA-256 hashes.

## Quick start

Prerequisites: Docker. This starts PostgreSQL, Redis, the mock providers, the API, the Worker and the
Admin console, then runs one payment end to end:

```bash
cp .env.example .env        # fake demo values; change the passwords if you like
./scripts/demo.sh           # = docker compose --profile full up -d --build, then a payment end to end
```

![scripts/demo.sh: a payment through MockPay A, settled by the signed callback and read back through the tenant and support APIs](docs/images/demo.gif)

*A real run of `scripts/demo.sh` against the Docker stack, replayed at its recorded timing
(`scripts/record-demo.sh` + `tools/screenshots/make_gif.py`).*

Or just start the stack:

```bash
docker compose --profile full up -d --build
```

| Service | URL |
|---|---|
| API (Swagger UI) | http://localhost:5062/swagger |
| Admin console | http://localhost:5282 (sign in with `ADMIN_EMAIL` / `ADMIN_PASSWORD` from `.env`) |
| Mock providers (Swagger UI) | http://localhost:5124/swagger |

The API seeds **Demo Tenant**, whose API key is `DEMO_API_KEY` and support key is `DEMO_SUPPORT_KEY`.
Without `--profile full`, `docker compose up -d` starts only PostgreSQL and Redis, for running the
services from an IDE.

## API examples

```bash
API=http://localhost:5062
KEY=pbk_demo-only-change-me          # DEMO_API_KEY from .env (fake, demo only)
SUPPORT_KEY=pbs_demo-only-change-me  # DEMO_SUPPORT_KEY from .env (fake, demo only)

# Create a payment (Idempotency-Key is required)
curl -s -X POST "$API/v1/payments" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: order-1001" -H "Content-Type: application/json" \
  -d '{"reference":"ORDER-1001","amount":150.00,"currency":"THB","provider":"mockpay-a"}'
# 201 {"reference":"ORDER-1001","amount":150.00,"currency":"THB","provider":"mockpay-a","status":"Pending",...}

# About two seconds later the mock provider's signed callback has arrived
curl -s "$API/v1/payments/ORDER-1001" -H "X-Api-Key: $KEY"
# 200 {..."status":"Succeeded"...}

# Same Idempotency-Key + same body  -> the stored response again
# Same Idempotency-Key + other body -> 422 application/problem+json

# A payout through MockPay B
curl -s -X POST "$API/v1/payouts" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: payout-2001" -H "Content-Type: application/json" \
  -d '{"reference":"PAYOUT-2001","amount":20.50,"currency":"THB","provider":"mockpay-b"}'

# Make the mock misbehave (demo/dev only): timeout, malformed, accepted_incomplete, duplicate_callback
curl -s -X POST "$API/v1/payments" \
  -H "X-Api-Key: $KEY" -H "Idempotency-Key: order-1002" -H "Content-Type: application/json" \
  -d '{"reference":"ORDER-1002","amount":1.00,"currency":"THB","provider":"mockpay-b","providerOptions":{"simulate":"duplicate_callback"}}'

# Read-only support view for the AI chat agent (separate key type)
curl -s "$API/support/v1/payments/ORDER-1001" -H "X-Api-Key: $SUPPORT_KEY"
# 200 {"reference":"ORDER-1001","status":"Succeeded","amount":150.00,"currency":"THB","provider":"mockpay-a","failureCode":null,...}
curl -s "$API/support/v1/payouts/PAYOUT-2001" -H "X-Api-Key: $SUPPORT_KEY"
```

Errors are RFC 7807 `application/problem+json`. Requests over the per-key limit get 429 with `Retry-After`.

## Admin console

![Admin walkthrough: sign in, dashboard, edit a provider account with unsaved-change badge, save, payments with the verified callback log, audit log](docs/images/admin-walkthrough.gif)


| | |
|---|---|
| ![Dashboard](docs/images/admin-dashboard.png) | ![Config editor](docs/images/admin-config-editor.png) |
| Daily totals from the `daily_payment_summary` materialized view | Master–detail editor: status badges, unsaved-change badge, secrets never shown |
| ![Payments](docs/images/admin-payments.png) | ![Tenants](docs/images/admin-tenants.png) |
| Server-side filters and paging, callback log per payment | Tenants, one-time API and support keys |

The screenshots show the Thai UI; English is one click away in the sidebar.

Roles: **Admin** manages everything, **Operator** edits configuration and channels, **Viewer** can only
read. Every action checks the role on the server as well; the UI only hides buttons.

### AI support chat

| | |
|---|---|
| ![Bot settings](docs/images/admin-bot-settings.png) | ![Chat window](docs/images/admin-chat.png) |
| Bot on/off per tenant, origins, embed code and token sample | Floating chat: pick a tenant, answers stream in |

The console talks to AiSupportChat from its server with a **staff token** made for each call:
`base64url(json) "." base64url(HMAC-SHA256(secret, first part))` with the staff member's id, name and
role, the tenant, a random `jti` and a 5-minute lifetime. Configure it with user-secrets or environment
variables (without them the chat and the page say "not available" and nothing else changes):

```bash
dotnet user-secrets --project src/Platform.Admin set "AiSupportChat:BaseUrl" "http://localhost:5090/"
dotnet user-secrets --project src/Platform.Admin set "AiSupportChat:StaffTokenSecret" "<same value as AiSupportChat's Security:StaffTokenSecret, 32+ bytes>"
# optional, for the embed code when shops reach AiSupportChat at another address:
dotnet user-secrets --project src/Platform.Admin set "AiSupportChat:PublicUrl" "https://chat.example/"
```

- **Turning a bot on** issues a new `aisupportchat` support key and hands it to AiSupportChat. If that
  call fails, the new key is revoked at once, so no key stays active that AiSupportChat does not hold.
  Repeating it replaces the key.
- **Turning it off** tells AiSupportChat and revokes the key, even when AiSupportChat cannot be reached
  (the page then asks to press again so AiSupportChat also forgets it).
- **Who can do what:** every role can use the chat window (which conversations each role sees is decided
  by AiSupportChat). Viewers do not see the Bot settings page. Operators can change everything on it
  except AI API keys and the widget signing secret. Both services check the role, and every change is in
  the audit log with secrets masked.

## Observability and security

- **Logs**: Serilog, one JSON object per line outside Development (readable text in Development). Levels
  are set in the `Serilog` section of `appsettings.json`. Secrets, signatures and payloads are never logged.
- **Correlation id**: every service reads `X-Correlation-Id` (or creates one), returns it, adds it to every
  log line and sends it on every outgoing call (provider requests, tenant webhooks). The mock providers send
  it back on their callbacks. Worker jobs use one id per run.
- **Health**: `GET /health/live` (process is up) and `GET /health/ready` (PostgreSQL and Redis). Ready is
  503 only when PostgreSQL is down; without Redis it reports `Degraded` with 200, because requests are
  then served from the database.
- **Metrics and traces**: OpenTelemetry. Meter `PayBridge` has `paybridge.transactions.status_changes`
  (tags kind, provider, status) and `paybridge.provider.request.duration` (ms; tags provider, method,
  outcome), plus ASP.NET Core, HttpClient, Npgsql and Redis spans. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to
  export over OTLP.
- **Rate limiting**: `/v1` allows `RateLimiting:PermitLimit` requests per `RateLimiting:Window` per API key
  (default 600 per minute), then returns 429 with `Retry-After`. Support keys have their own budget. The
  limit is per API instance.
- **Admin hardening**: CSP without inline script, `X-Frame-Options: DENY`, `nosniff`, `no-referrer`,
  Permissions-Policy, HSTS and HTTPS redirection outside Development.
- **Swagger test endpoint** (Development only): `POST /dev/test-payment` takes the API key in the body, so
  a payment can be tried from Swagger UI. Its summary starts with `WARNING` because it creates a real
  payment. It is not mapped in any other environment.
- **Secrets**: none in the repository. Locally they live in `dotnet user-secrets` or `.env`, which git
  ignores; `.env.example` holds fake values only. CI runs gitleaks over the whole git history.

## Performance

Measured on 1,000 tenants, 2,000 provider accounts and 1,000,000 payments loaded with `tools/seed`. Each
fix was measured separately with `tools/bench` (median of 7 runs, time split into DB / cache / other).

| Scenario | Before | After | Fix |
|---|---:|---:|---|
| Payments page (1M rows, page 1) | 253 ms | 4.3 ms | no per-row subquery, `(CreatedAt, Id)` index, count capped at 10,000 |
| Payments page 400 | 266 ms | 3.4 ms | same, plus keyset paging instead of OFFSET |
| Filter by provider, last 7 days | 54 ms | 3.2 ms | `(Provider, CreatedAt)` index |
| Reference prefix search | 47 ms | 6.9 ms | `varchar_pattern_ops` index (keyset ordering costs ≈ 0.5 ms here, measured A/B) |
| Cache consistency check (1,000 tenants) | 5,423 ms | 379 ms | bulk DB reads + Redis `MGET` instead of N+1 |
| 1,000 cold cache misses | 2,697 ms | 1,754 ms | one query per miss instead of two |
| Fill the cache for 1,000 tenants | 2,670 ms (as misses) | 30.6 ms | bulk warm-up at startup: chunked loads + pipelined writes |
| Config editor render, 1,000 tenants | 5.4–6.5 ms | 2.8–3.3 ms | at most 200 rows rendered (A/B) |
| Save config of 100 tenants | 1,781 ms | 1,046 ms | one batch per tenant instead of N+1 |

"Before" is the first baseline; "After" is the last run of round 2. The dataset was reloaded between rounds,
so the two columns come from different loads of the same 1,000,000-payment data.

Machine, method, raw results, per-commit numbers and what is still not fixed:
**[docs/benchmark.md](docs/benchmark.md)**.

## Testing strategy

| Project | What it covers |
|---|---|
| `tests/Gateway.Integration.Tests` | Signers against Python-generated vectors (byte for byte), tamper tests, amount conversion edge cases, every `GatewayResult` mapping through a stub `HttpMessageHandler`, and a recording logger proving no secret is ever logged. Line coverage is enforced at ≥ 85 % in CI. |
| `tests/Platform.Core.Tests` | Every state-machine transition (allowed and forbidden), idempotency decisions, API key generation and hashing. |
| `tests/Platform.Admin.Tests` | bUnit tests of the config editor (dirty tracking, empty state, navigation lock), server-side role checks with a database that throws if touched, audit masking, and localization keys present in both languages. |
| `tests/Platform.Api.IntegrationTests` | The whole system in process: PostgreSQL and Redis in Testcontainers, the mock providers and the API through `WebApplicationFactory`, wired to each other without real network. Covers the payment flow through both providers, duplicate and forged callbacks, the idempotency races, the worker jobs (two workers, no double processing), Redis outage fallback, cache invalidation, health, rate limits, correlation ids, metrics, the support API and Admin headers. |

Rules: tests never call a real network, and a flaky test is fixed rather than skipped.
Run them with `dotnet test` (Docker must be running for the integration tests).

## Known limitations

These are deliberate scope limits of a portfolio project, not oversights:

- **Data Protection key ring is not encrypted at rest.** Provider and webhook secrets are encrypted with
  ASP.NET Data Protection, but the key ring itself sits unencrypted in the `data_protection_keys` table.
  Anyone who can read the database can therefore decrypt the secrets. In production, protect the keys with
  `ProtectKeysWithCertificate` or a cloud KMS (for example Azure Key Vault or AWS KMS) and keep the
  certificate or key outside the database.
- **Rate limits are per API instance** (in memory). Several API instances behind a load balancer each
  allow the full budget; a shared limiter would use the Redis `ratelimit` domain.
- **The Worker has no HTTP endpoint**, so it has no `/health` probes; use the process or container status.
- Performance items that are measured but not fixed yet (server-side tenant search for very large tenant
  counts, among others) are listed in [docs/benchmark.md](docs/benchmark.md#not-fixed-yet).

## Running from source

Prerequisites: .NET 10 SDK, Docker.

```bash
cp .env.example .env
docker compose up -d                    # PostgreSQL + Redis only
```

Secrets go in `dotnet user-secrets`, never in `appsettings*.json`:

```bash
dotnet user-secrets set "MockProviders:MockPayA:Secret" "<random-a>" --project src/MockProviders.Host
dotnet user-secrets set "MockProviders:MockPayB:Secret" "<random-b>" --project src/MockProviders.Host

dotnet user-secrets set "ConnectionStrings:Postgres" "Host=localhost;Port=5432;Database=paybridge;Username=paybridge;Password=<from .env>" --project src/Platform.Api
dotnet user-secrets set "DevSeed:ApiKey" "pbk_dev_<random>" --project src/Platform.Api
dotnet user-secrets set "DevSeed:MockPayASecret" "<random-a>" --project src/Platform.Api   # same as the mock
dotnet user-secrets set "DevSeed:MockPayBSecret" "<random-b>" --project src/Platform.Api   # same as the mock

# Worker and Admin need the same connection string; Admin also needs its first user
dotnet user-secrets set "ConnectionStrings:Postgres" "<same as above>" --project src/Platform.Worker
dotnet user-secrets set "ConnectionStrings:Postgres" "<same as above>" --project src/Platform.Admin
dotnet user-secrets set "AdminSeed:Email" "admin@paybridge.local" --project src/Platform.Admin
dotnet user-secrets set "AdminSeed:Password" "<12+ chars, upper, lower, digit, symbol>" --project src/Platform.Admin
```

```bash
dotnet run --project src/MockProviders.Host --launch-profile http   # http://localhost:5124/swagger
dotnet run --project src/Platform.Api --launch-profile http         # http://localhost:5062/swagger
dotnet run --project src/Platform.Worker
dotnet run --project src/Platform.Admin --launch-profile http       # http://localhost:5282
dotnet run --project src/Platform.Worker -- consistency-check       # compare Redis with the database
```

### Database migrations

Migrations live in `src/Platform.Core/Data/Migrations` (Admin's Identity tables live in
`src/Platform.Admin/Security/Migrations`). Development and the Docker stack apply them on startup.

```bash
# add a migration (no database needed)
dotnet ef migrations add <Name> --project src/Platform.Core --context AppDbContext --output-dir Data/Migrations

# apply to a database explicitly
PAYBRIDGE_DESIGN_CONNECTION="Host=localhost;Port=5432;Database=paybridge;Username=paybridge;Password=<pw>" \
  dotnet ef database update --project src/Platform.Core --context AppDbContext

# generate an idempotent SQL script for review or deployment
dotnet ef migrations script --idempotent --project src/Platform.Core --context AppDbContext -o migrate.sql
```

## Repository layout

| Path | Contents |
|---|---|
| `src/Gateway.Integration` | Provider protocols (contracts, signers, amount converters, API clients, callback verifiers). No project references. |
| `src/Platform.Core` | Entities, read-write and read-only EF Core contexts, services, Redis cache, observability. |
| `src/Platform.Api` | Tenant API, provider callbacks, support API, dev-only tools. |
| `src/Platform.Worker` | Poller, expiry, reconciliation, outbox dispatcher, dashboard refresh, `consistency-check`. |
| `src/Platform.Admin` | Blazor Server admin console. |
| `src/MockProviders.Host` | The two simulated providers. |
| `src/*/Dockerfile` | Multi-stage images (SDK build → ASP.NET runtime, non-root). |
| `tests/` | See [Testing strategy](#testing-strategy). |
| `tools/test-vectors` | Python generator of the signature vectors (`generate.py --check` runs in CI). |
| `tools/seed`, `tools/bench` | Benchmark dataset loader and benchmark harness. |
| `tools/screenshots` | Playwright script that captures `docs/images` and fails on browser console errors. |
| `scripts/demo.sh` | End-to-end demo on the Docker stack. |
| `docs/` | ADRs, benchmark, screenshots. |
