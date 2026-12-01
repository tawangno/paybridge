# Benchmark

Every number on this page was measured in this repository with `tools/bench` on the dataset produced by
`tools/seed`. The raw output of each run is committed in [`docs/benchmark/`](benchmark/), one file per
step, and each fix is a separate commit. Nothing on this page is estimated.

## Machine

| | |
|---|---|
| CPU | Intel Core i9-13900K (32 logical CPUs) |
| RAM | 32 GB (Docker Desktop VM: 15.5 GB) |
| Disk | NVMe SSD (WD_BLACK SN770) |
| OS | Windows 11 (10.0.26300), Docker Desktop 29.8.1 (WSL 2, linux/amd64) |
| Database | PostgreSQL 16.16 in Docker, default configuration |
| Cache | Redis 7.4.12 in Docker, default configuration |
| Runtime | .NET 10.0.15, Release build; app and benchmark run on the host, Postgres and Redis in containers |

## Dataset (`tools/seed`)

Binary `COPY` into a dedicated `paybridge_bench` database (the tool refuses any database whose name does not
contain `bench`, because it truncates every table). Loading took about 20 s.

| Table | Rows | Notes |
|---|---:|---|
| tenants | 1,000 | 5 % disabled, half with a webhook |
| provider_accounts | 2,000 | one per tenant and provider (MockPay A/B); ~10 % switched off |
| payments | 1,000,000 | last 180 days; skewed: a few busy tenants, a long tail; 85 % Succeeded, 7 % Failed, 3 % Expired, 5 % Pending |
| payouts | 200,000 | added for the ADR 0002 experiment (not used by the scenarios below) |
| audit_logs | 100,000 | added for the ADR 0002 experiment |

The payouts and audit rows were added after the scenario runs below, which therefore ran on tenants,
accounts and payments only. The generator uses a fixed random seed, so a re-seed produces the same payments
(dates are relative to the time of loading).

The spec asked for 200 tenants **and** 2,000 provider accounts. The schema allows one account per tenant and
provider (unique index), and there are two providers, so 200 tenants can have at most 400 accounts. The
seed keeps the 2,000 accounts and uses 1,000 tenants; both counts are command-line options.

## Method

- Each scenario runs once as a warm-up and then 7 times; the median is reported (min–max is in the raw
  files).
- **DB** = total duration of Npgsql command spans (Npgsql's built-in `ActivitySource`).
  **Cache** = total duration of `PayBridge.Cache` spans, which wrap every Redis round trip.
  **Other** = total − DB − Cache: Blazor rendering, EF Core materialisation, connection handling and
  anything else on the CPU. Spans are collected with an `ActivityListener`, the .NET OpenTelemetry tracing
  API, so the same spans reach an OpenTelemetry exporter once one is configured.
- Pages are rendered with Blazor's `HtmlRenderer` (static render of the real component, with its real
  services), so "Other" includes the component render.
- Caveat: an explicit transaction's `COMMIT` is not a command span, so for writes that EF wraps in a
  transaction (more than one statement in `SaveChanges`) the commit time falls into "Other". Compare the
  **Total** column for writes.

## Scenarios

| Scenario | What it does |
|---|---|
| `editor.open` | Render the config editor (all 1,000 tenants in the list) and load one tenant's detail |
| `editor.save-100` | Load, edit and save the config of 100 tenants one after another, as an operator would |
| `payments.page` | Render the Payments page: no filter, page 1 of 1,000,000 |
| `payments.filter-status` | Status = Pending |
| `payments.filter-provider-7d` | Provider = mockpay-b, last 7 days |
| `payments.filter-reference` | Reference starts with `SEED-0099` |
| `payments.page-400` | Page 400 (OFFSET 9,975) |
| `cache.cold-1000` | Read the config of all 1,000 tenants with an empty cache |
| `cache.consistency-check` | `consistency-check` over a fully cached Redis (1,000 configs + 3,000 index keys) |

## Before / after

Total time, median, in ms. Each column is the state after that commit (cumulative).

| Scenario | Baseline | 1 · batch save | 2 · bulk DB reads | 3 · Redis MGET | 4 · projection | 5 · indexes | Change |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.save-100` | **1,781** | **1,094** | 1,190 | 1,175 | 1,218 | 1,153 | −35 % |
| `cache.consistency-check` | **5,423** | 5,842 | **1,791** | **378** | 416 | 416 | −92 % |
| `payments.page` | **253** | 247 | 258 | 255 | **103** | **25** | −90 % |
| `payments.page-400` | **266** | 259 | 271 | 267 | **113** | **27** | −90 % |
| `payments.filter-provider-7d` | **54** | 53 | 55 | 57 | 51 | **3.8** | −93 % |
| `payments.filter-reference` | **47** | 48 | 48 | 47 | 50 | **6.7** | −86 % |
| `payments.filter-status` | 4.8 | 4.6 | 5.0 | 4.9 | 5.5 | 5.2 | already indexed |
| `editor.open` | 8.9 | 10.1 | 9.1 | 9.8 | 8.9 | 11.7 | not a problem at this size |
| `cache.cold-1000` | 2,697 | 2,365 | 2,531 | 2,597 | 2,479 | 2,431 | not changed (see below) |

Bold marks the step that targeted the scenario. Other differences between columns of the same scenario
(about ±10 %) are run-to-run noise on a desktop machine.

### Round trips

| Scenario | Before | After |
|---|---|---|
| `editor.save-100` | 1,000 DB commands, 200 Redis calls | 600 DB commands, 100 Redis calls |
| `cache.consistency-check` | 5,001 DB commands, 4,000 Redis calls | 6 DB commands, 8 Redis calls |
| `payments.page` | DB 252 ms in 2 commands | DB 24 ms in 3 commands |

## What each fix was

1. **N+1 → batch: saving a tenant's config** (`e317cb4`). Each save ran 10 commands: a read and a write per
   provider account, an audit insert per account and a full re-read of the config to check the webhook.
   Now the accounts are read once and written in one `SaveChanges`, the audit rows go in one insert, the
   webhook check reads one column and the cache is invalidated once. Validation also moved before the
   first write, so a bad entry can no longer leave a tenant half saved. The remaining 6 commands per tenant
   include the 2 the editor uses to load the tenant.
2. **N+1 → batch: consistency-check database reads** (`a325e1c`). One or two queries per cached key
   became six queries in total: the keys are collected first and their tenants, accounts and index
   mappings are loaded in bulk.
3. **Redis pipeline/batch: consistency-check reads** (`6852c24`). One `GET` per key became `MGET` in
   batches of 500. Cache time went from 1,764 ms to 350 ms.
4. **Projection: Payments list** (`4b3f35a`). The tenant name was projected with a correlated subquery.
   `EXPLAIN ANALYZE` showed Postgres evaluating it for every row it sorted and skipped (10,000 loops for
   page 400), not for the 25 rows on the page. The page now selects only the displayed columns and reads
   the names of its distinct tenants in one extra query.
5. **Missing indexes** (`b529809`). The list was sorted by a parallel sequential scan and top-N heapsort of
   1,000,000 rows on every page. Added `(CreatedAt)`, `(Provider, CreatedAt)` and `Reference` with
   `varchar_pattern_ops` (a `LIKE 'x%'` prefix search cannot use a plain btree under the `en_US.utf8`
   collation) on payments and payouts.

## Round 2 (2026-12-01)

Three of the items left open after round 1, fixed one commit at a time on the same 1,000,000 payments.
Column 6 is a fresh "before" measurement of `main` at that point. The dataset was reloaded between the
rounds (same generator and seed, dates relative to the new load, payouts and audit rows added), so compare
numbers within a round, not across rounds. Median of 7 runs, ms.

| Scenario | 6 · before | 7 · capped count | 8 · keyset paging | 9 · one-query config | Change |
|---|---:|---:|---:|---:|---:|
| `payments.page` | **19.5** | **3.8** | 4.1 | 4.3 | −78 % |
| `payments.page-400` (rows 9,976–10,000) | **24.9** | **7.5** | **2.9** | 3.4 | −86 % |
| `payments.filter-status` | 5.2 | 2.8 | 3.0 | 2.8 | −46 % |
| `payments.filter-provider-7d` | 3.8 | 3.3 | 3.1 | 3.2 | about the same |
| `payments.filter-reference` | 4.2 | 4.3 | 6.7 | 6.9 | **+64 %, see below** |
| `cache.cold-1000` | **2,362** | 2,366 | 2,320 | **1,754** | −26 % (2,000 → 1,000 DB commands) |
| `editor.save-100` | 1,136 | 1,134 | 1,169 | 1,046 | noise |
| `cache.consistency-check` | 417 | 383 | 375 | 379 | noise |

7. **Capped count** (`aabb5b5`). The total stops at 10,001 rows (`COUNT(*)` over a `LIMIT`ed subquery). Above
   10,000 the pager shows "more than 10,000 items" and keeps paging while pages are full. The unfiltered
   count had been most of the page time.
8. **Keyset paging** (`16ce78e`). Pages continue after the previous page's last `(CreatedAt, Id)` instead of
   using OFFSET, served by a new `(CreatedAt, Id)` index (replacing `(CreatedAt)`), so page 400 costs the
   same as page 1. The predicate is written `CreatedAt <= c AND (CreatedAt < c OR Id < id)`. With only the
   `OR`, Postgres used it as a filter and walked every newer row first: `EXPLAIN (ANALYZE, BUFFERS)` showed
   10,103 buffers against 30. The migration builds the new indexes `CONCURRENTLY` before dropping the old
   ones `CONCURRENTLY`.
9. **One query per cache miss** (`129871c`). The tenant and its accounts come back in one query instead of
   two.

**Reference prefix search after keyset paging (resolved in round 3).** In round 2 the separate runs
showed `payments.filter-reference` going from about 4.3 to 6.7 ms, and `EXPLAIN` gave the same plan and
server time for the old and new query. An interleaved A/B in round 3 (old and new build run alternately on
the same database, [raw](benchmark/12-ab-tests.md)) puts the real cost of the keyset ordering for this
query at about **0.5 ms (≈ 7 %)**. The rest was drift between runs taken at different times. The old
build itself measured 4.3 ms on one day and about 7 ms on another.

## Round 3 (2026-12-01)

Small differences (a few ms) between runs taken at different times turned out to be unreliable: the
same build moved by 2–3 ms between sessions. From here on, small changes are measured as **interleaved
A/B runs**. Two builds run alternately against the same database, one built from a git worktree at the
older commit ([raw](benchmark/12-ab-tests.md)). Large effects still show up in the normal runs
([before](benchmark/10-before-round-3.md), [after warm-up](benchmark/11-cache-warm-up.md)).

| Change | Measurement | Before | After |
|---|---|---:|---:|
| **Bulk cache warm-up at startup** (`8d38231`): `TenantConfigCache.WarmAsync` loads tenants in chunks of 500 and writes each chunk in one pipelined batch, run in the background by `CacheWarmupService` | 1,000 tenants into an empty cache (same run) | 2,670 ms as 1,000 cache misses (1,000 DB commands, 2,000 Redis calls) | **30.6 ms** (7 DB commands, 2 Redis calls) |
| **Editor list capped at 200 rows** (`4db0d66`): the first 200 matches are rendered and the list asks for a narrower search beyond that | `editor.open`, 3 A/B pairs | render 5.4–6.5 ms, total 12.3–13.8 ms | render **2.8–3.3 ms**, total 8.7–9.6 ms |

Blazor's `Virtualize` was tried for the editor list first. In Edge its spacer elements were blocked by the
Admin CSP (`style-src 'self'` forbids inline style attributes), so the list could not scroll past the first
rows. Capping the list keeps the CSP strict.

## Not fixed yet

- **Editor list data.** The list now renders at most 200 rows, but `ListTenantsAsync` still loads every
  tenant (1,000 rows, a few ms). At tens of thousands of tenants the search should move to the server
  (a `LIKE` query with a limit).
- **Warm-up versus later misses.** Warm-up covers startup and Redis restarts. A config whose 10-minute TTL
  expires is still a single miss (1 query + 2 Redis calls), which is the intended cache-aside cost.
- **Older index migrations** (`AddTransactionListIndexes`) used plain `CREATE INDEX`. They were already
  applied and are left unchanged. New index migrations use `CONCURRENTLY`, as `KeysetPagingIndexes` does.
- **No `(TenantId, CreatedAt)` index.** It would make the ADR 0002 per-tenant history query cheaper (17–25 ms
  for the busiest tenant). No product query filters payments by tenant and date today, so it was not
  added: an unused index only slows down writes.

## Reproduce

```bash
export PAYBRIDGE_BENCH_CONNECTION="Host=localhost;Port=5432;Database=paybridge_bench;Username=...;Password=..."
export PAYBRIDGE_BENCH_REDIS="localhost:6379"   # the benchmark uses Redis database 1
dotnet run --project tools/seed  -c Release
dotnet run --project tools/bench -c Release -- --label mine --out "$PWD/docs/benchmark/mine.md"
dotnet run --project tools/bench -c Release -- --adr0002 --out "$PWD/docs/benchmark/adr-0002-explain.md"
```

Use absolute paths for `--out`: `dotnet run` starts the program in the project directory.
