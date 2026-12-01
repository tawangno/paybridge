# Benchmark: 7 capped count (10,000+)

- Date (UTC): 2026-12-01 06:00
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 10.1 | 4.2 | 3 | 0.0 | 0 | 6.0 | 7.7–15.9 |
| `editor.save-100` | 1134.2 | 391.2 | 600 | 61.3 | 100 | 681.7 | 979.5–1352.5 |
| `payments.page` | 3.8 | 2.7 | 3 | 0.0 | 0 | 1.1 | 3.4–4.6 |
| `payments.filter-status` | 2.8 | 2.2 | 3 | 0.0 | 0 | 0.6 | 2.6–3.6 |
| `payments.filter-provider-7d` | 3.3 | 2.6 | 3 | 0.0 | 0 | 0.7 | 3.1–3.7 |
| `payments.filter-reference` | 4.3 | 3.5 | 3 | 0.0 | 0 | 0.7 | 4.1–4.6 |
| `payments.page-400` | 7.5 | 6.9 | 3 | 0.0 | 0 | 0.6 | 7.2–8.1 |
| `cache.cold-1000` | 2366.2 | 1075.8 | 2000 | 867.1 | 2000 | 408.1 | 2274.6–2452.6 |
| `cache.consistency-check` | 382.8 | 11.7 | 6 | 351.3 | 8 | 13.3 | 372.3–418.8 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
