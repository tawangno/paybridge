# Benchmark: 4 page first, then tenant names (projection)

- Date (UTC): 2026-11-30 16:05
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 8.9 | 4.7 | 3 | 0.0 | 0 | 3.8 | 7.9–29.3 |
| `editor.save-100` | 1217.9 | 424.8 | 600 | 60.5 | 100 | 720.1 | 1049.2–1303.5 |
| `payments.page` | 102.5 | 101.2 | 3 | 0.0 | 0 | 1.3 | 100.0–106.2 |
| `payments.filter-status` | 5.5 | 4.7 | 3 | 0.0 | 0 | 0.8 | 4.9–6.4 |
| `payments.filter-provider-7d` | 50.8 | 49.3 | 3 | 0.0 | 0 | 0.9 | 49.1–52.3 |
| `payments.filter-reference` | 50.3 | 49.4 | 3 | 0.0 | 0 | 0.9 | 48.6–61.3 |
| `payments.page-400` | 113.0 | 112.3 | 3 | 0.0 | 0 | 0.7 | 111.0–119.6 |
| `cache.cold-1000` | 2479.0 | 1151.3 | 2000 | 904.8 | 2000 | 409.7 | 2391.7–2545.2 |
| `cache.consistency-check` | 416.3 | 52.1 | 6 | 350.9 | 8 | 14.0 | 373.6–425.5 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
