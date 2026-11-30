# ADR 0002 — LINQ first; SQL functions only for what LINQ cannot express

- Status: Accepted
- Date: 2026-11-30

## Context

Some admin and support queries combine several sources and filter on JSON. A typical one is a tenant's
**activity feed**: the latest events from payments, payouts and audit entries whose JSON says a provider
channel was switched off, newest first. This can be written either as LINQ (EF Core generates the SQL) or
as a SQL function that the application calls.

To decide on numbers rather than opinion, the same query was implemented three ways and run against the
benchmark dataset (1,000,000 payments, 200,000 payouts, 100,000 audit entries; see
[benchmark.md](../benchmark.md)) for the busiest tenant over the last 30 days, limit 50:

1. **LINQ**: three projections to a common shape, `Concat` (→ `UNION ALL`), `OrderByDescending`, `Take`.
2. **SQL function, `LANGUAGE sql STABLE`**: same `UNION ALL`, with a real JSON filter
   (`"NewValues"::jsonb ->> 'IsEnabled' = 'false'`).
3. **The same function in PL/pgSQL** (`RETURN QUERY`).

The code is in `tools/bench/Adr0002.cs`; the functions live in a `bench` schema of the benchmark database
only. The full generated SQL and `EXPLAIN (ANALYZE, BUFFERS)` output are in
[benchmark/adr-0002-explain.md](../benchmark/adr-0002-explain.md).

## Results

| | LINQ | SQL function (`sql`) | PL/pgSQL function |
|---|---:|---:|---:|
| Wall time incl. materialisation (median of 7) | 19.5 ms | 18.7 ms | 18.4 ms |
| `EXPLAIN ANALYZE` execution time | 24.5 ms | 16.7 ms | 41.2 ms |
| Buffers touched (hit + read) | 9,826 | 9,826 | 21,811 |
| Plan visible to `EXPLAIN` | yes | yes (inlined) | no, only `Function Scan` |
| Same 50 rows, same order | yes | yes | yes |

- The `LANGUAGE sql` function is **inlined** by the planner: its `EXPLAIN` shows the same plan as the LINQ
  query, node for node (three bitmap index scans → `Append` → top-N heapsort, 9,826 buffers). The
  `EXPLAIN` times differ only because 3,623 of the LINQ run's blocks had to be read into shared buffers
  (default 128 MB, smaller than the dataset). In an earlier run both took 17–18.5 ms, and the wall times
  are within 1 ms of each other.
- The PL/pgSQL version hides its plan behind a `Function Scan`. Its wall time was the same here, but the
  plan cannot be inspected from the caller. Under `EXPLAIN` it touched more than twice as many buffers
  (21,811), and there is no way to see why from the outside.
- The real difference is the **JSON filter**. The column is `text`, and LINQ has no way to cast and reach
  into it, so the LINQ version filters with `LIKE '%"IsEnabled":false%'`. That works only because our own
  serializer always writes exactly that form; whitespace, key order or `"IsEnabled": false` written by any
  other tool would be missed silently. LINQ also cannot extract `MerchantId` on the server, so the LINQ
  version returns the whole JSON and leaves parsing to the caller. The SQL version says what it means and
  returns only the field.

## Decision

1. **Write queries in LINQ by default.** It is type-checked, refactor-safe, composes (filters and paging
   are added in C#) and needs no migration to change. For this kind of query it produces the same plan as
   hand-written SQL.
2. **Use a SQL function when the query needs something LINQ cannot express correctly**, such as operators
   on JSON stored as text, `LATERAL`, window functions EF does not translate, or recursive CTEs. Then:
   - write it as `LANGUAGE sql STABLE` with a single `SELECT`, so the planner can inline it and `EXPLAIN`
     stays useful; use PL/pgSQL only when procedural logic is unavoidable;
   - create it in a migration (`migrationBuilder.Sql`), never by hand, and call it with
     `Database.SqlQuery<T>` with parameters;
   - cover it with an integration test against real Postgres (Testcontainers), because the compiler no
     longer checks it.
3. **If JSON is queried often, change the storage instead of the query.** A `jsonb` column with a mapped
   type lets LINQ filter on JSON directly (Npgsql translates it). `audit_logs.NewValues` stays `text` for
   now because nothing in the product filters on it yet.

## Consequences

- Most queries stay in C#, and the generated SQL can be inspected with `ToQueryString()`.
- Every SQL function becomes a versioned schema object with its own test, which is the cost that justifies
  using one only when needed.
- The activity-feed query is not part of the product. It was written to make this decision. Both versions
  would gain from a `(TenantId, CreatedAt)` index, which is listed under "Not fixed yet" in the benchmark.
