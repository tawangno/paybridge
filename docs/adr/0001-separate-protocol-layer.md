# ADR 0001 — Separate the provider protocol layer from business logic

- Status: Accepted
- Date: 2026-11-30

## Context

PayBridge talks to several payment providers. Each provider has its own wire
protocol: field names, signature scheme (sorted key/value + SHA-256 for
MockPay A, JCS + HMAC-SHA256 for MockPay B), amount encoding (minor units vs.
two-decimal strings), callback format and failure behaviour.

The business side — tenants, idempotency, the payment state machine, the
ledger, retries and reconciliation — is the same no matter which provider
carries a payment.

If the two concerns are mixed, every new provider touches business code, protocol
bugs (a wrong signature, a rounding mistake) hide behind database and HTTP
setup in tests, and secrets and raw payloads leak into places that should never
see them.

## Decision

All provider-specific protocol code lives in a single project,
`Gateway.Integration`, which:

1. **References no other project in the solution.** Hosts (`Platform.Api`,
   `Platform.Worker`, `Platform.Admin`) depend on it, never the reverse. A test
   enforces that its assembly has no references to `Platform.*` or
   `MockProviders.*`.
2. **Exposes a provider-neutral surface:** `IPaymentProvider`
   (`CreatePaymentAsync`, `GetPaymentAsync`, `CreatePayoutAsync`,
   `VerifyCallback`) and `GatewayResult<T>`, whose `Status` distinguishes
   `Success`, `Rejected`, `AcceptedButIncomplete`, `MalformedResponse`,
   `Timeout` and `TransportError`.
3. **Splits each provider into small, separately testable pieces:** wire
   contracts, a pure `Signer`, an `AmountConverter` (`decimal` ↔ wire), an
   `ApiClient` over an injected `HttpClient`, and a constant-time
   `CallbackVerifier`.
4. **Does no persistence and no business decisions.** It reports what happened
   on the wire; `Platform.Core` decides what that means (for example, that
   `AcceptedButIncomplete` must never be retried as a new create).
5. **Logs through its own `IGatewayLogger` abstraction**, so it carries no
   logging framework dependency and tests can assert that secrets never appear
   in log output.

## Consequences

Positive

- Adding a provider means adding a folder under `Providers/` and a registration;
  business code does not change.
- Signatures and amount conversion are pure functions, checked against
  independently generated test vectors (`tools/test-vectors`) without HTTP or a
  database.
- Every failure mode is an explicit status, so retry and reconciliation rules in
  the business layer can be exhaustive.
- The secret-handling surface is small and auditable.

Negative

- An extra mapping step between provider-neutral results and domain entities.
- Some duplication between providers (each has its own contracts and converter)
  in exchange for isolation.
- The dependency rule is enforced by a test and review rather than by the
  compiler alone.
