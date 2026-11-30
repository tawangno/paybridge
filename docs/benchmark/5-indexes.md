# Benchmark: 5 list indexes on payments/payouts

- Date (UTC): 2026-11-30 16:07
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 11.7 | 5.8 | 3 | 0.0 | 0 | 6.0 | 9.6–20.7 |
| `editor.save-100` | 1153.0 | 397.9 | 600 | 59.0 | 100 | 696.1 | 982.2–1429.5 |
| `payments.page` | 25.0 | 23.6 | 3 | 0.0 | 0 | 1.3 | 24.5–27.8 |
| `payments.filter-status` | 5.2 | 4.5 | 3 | 0.0 | 0 | 0.7 | 4.7–7.2 |
| `payments.filter-provider-7d` | 3.8 | 3.1 | 3 | 0.0 | 0 | 0.7 | 3.6–4.6 |
| `payments.filter-reference` | 6.7 | 5.8 | 3 | 0.0 | 0 | 0.8 | 6.4–7.4 |
| `payments.page-400` | 26.9 | 26.2 | 3 | 0.0 | 0 | 0.7 | 25.3–28.9 |
| `cache.cold-1000` | 2430.6 | 1142.1 | 2000 | 880.4 | 2000 | 420.4 | 2360.2–2683.7 |
| `cache.consistency-check` | 415.7 | 52.0 | 6 | 351.0 | 8 | 13.7 | 374.0–681.9 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
