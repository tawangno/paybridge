# PayBridge

[![CI](https://github.com/tawangno/paybridge/actions/workflows/ci.yml/badge.svg)](https://github.com/tawangno/paybridge/actions/workflows/ci.yml)

PayBridge is a multi-tenant payment gateway built on .NET 10. It sits between
merchant tenants and multiple payment providers. Each provider's wire protocol
(signatures, amount encoding, callbacks) lives in an isolated integration layer.
The platform handles idempotent payment and payout APIs, a payment state
machine, an append-only ledger, callback verification, background polling,
reconciliation and an admin console. Two simulated providers, MockPay A and
MockPay B, let the whole flow run locally without any real payment service.

## Running locally

> Placeholder — full instructions arrive as features land (see
> [docs/PROGRESS.md](docs/PROGRESS.md)).

Prerequisites: .NET 10 SDK, Docker.

```bash
cp .env.example .env          # then set your own local values
docker compose up -d          # PostgreSQL 16 + Redis 7
dotnet build
dotnet test
```

## Documentation

- [Progress](docs/PROGRESS.md)
- [ADR 0001 — Separate protocol layer](docs/adr/0001-separate-protocol-layer.md)
