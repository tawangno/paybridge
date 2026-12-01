# Benchmark: 11 bulk cache warm-up

- Date (UTC): 2026-12-01 07:31
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 11.2 | 5.7 | 3 | 0.0 | 0 | 5.2 | 9.8–24.4 |
| `editor.save-100` | 1241.0 | 477.8 | 600 | 73.5 | 100 | 717.2 | 1188.2–1575.9 |
| `payments.page` | 8.7 | 7.3 | 3 | 0.0 | 0 | 1.4 | 4.6–14.6 |
| `payments.filter-status` | 3.7 | 2.9 | 3 | 0.0 | 0 | 0.7 | 3.2–5.4 |
| `payments.filter-provider-7d` | 4.6 | 3.6 | 3 | 0.0 | 0 | 1.0 | 3.9–5.1 |
| `payments.filter-reference` | 5.5 | 4.6 | 3 | 0.0 | 0 | 0.9 | 5.3–6.4 |
| `payments.page-400` | 7.9 | 7.0 | 3 | 0.0 | 0 | 0.8 | 3.6–13.0 |
| `cache.cold-1000` | 2670.2 | 981.2 | 1000 | 1195.3 | 2000 | 503.4 | 2543.9–2822.9 |
| `cache.warm-1000` | 30.6 | 11.8 | 7 | 12.4 | 2 | 4.9 | 23.9–54.7 |
| `cache.consistency-check` | 381.0 | 11.5 | 6 | 351.2 | 8 | 15.4 | 375.8–418.0 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400 (rows 9,976-10,000) via keyset cursor
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.warm-1000`: Warm the cache for all 1,000 tenants at once (TenantConfigCache.WarmAsync: chunks of 500, pipelined writes)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
