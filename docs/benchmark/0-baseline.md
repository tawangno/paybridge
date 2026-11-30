# Benchmark: 0 baseline

- Date (UTC): 2026-11-30 15:55
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 8.9 | 4.4 | 3 | 0.0 | 0 | 3.9 | 7.8–16.9 |
| `editor.save-100` | 1781.4 | 1349.6 | 1000 | 110.6 | 200 | 264.3 | 1647.5–1950.1 |
| `payments.page` | 252.7 | 251.8 | 2 | 0.0 | 0 | 1.0 | 250.2–255.9 |
| `payments.filter-status` | 4.8 | 4.2 | 2 | 0.0 | 0 | 0.6 | 4.5–5.5 |
| `payments.filter-provider-7d` | 54.3 | 53.6 | 2 | 0.0 | 0 | 0.7 | 52.8–56.4 |
| `payments.filter-reference` | 46.6 | 45.7 | 2 | 0.0 | 0 | 0.9 | 45.8–52.7 |
| `payments.page-400` | 265.8 | 265.2 | 2 | 0.0 | 0 | 0.5 | 262.9–268.9 |
| `cache.cold-1000` | 2697.0 | 1253.7 | 2000 | 977.4 | 2000 | 454.2 | 2410.7–2841.2 |
| `cache.consistency-check` | 5423.3 | 2811.1 | 5001 | 1807.1 | 4000 | 792.0 | 5157.7–5657.1 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
