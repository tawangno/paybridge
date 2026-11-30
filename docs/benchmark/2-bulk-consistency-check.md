# Benchmark: 2 bulk DB reads in consistency-check (N+1)

- Date (UTC): 2026-11-30 16:01
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 9.1 | 5.2 | 3 | 0.0 | 0 | 3.8 | 8.1–20.6 |
| `editor.save-100` | 1190.4 | 408.7 | 600 | 61.2 | 100 | 700.1 | 1077.5–1332.4 |
| `payments.page` | 258.2 | 257.0 | 2 | 0.0 | 0 | 1.1 | 254.5–266.5 |
| `payments.filter-status` | 5.0 | 4.4 | 2 | 0.0 | 0 | 0.5 | 4.4–6.2 |
| `payments.filter-provider-7d` | 54.7 | 54.1 | 2 | 0.0 | 0 | 0.7 | 51.9–57.3 |
| `payments.filter-reference` | 47.5 | 46.7 | 2 | 0.0 | 0 | 0.8 | 47.3–50.6 |
| `payments.page-400` | 270.9 | 270.3 | 2 | 0.0 | 0 | 0.5 | 259.5–279.9 |
| `cache.cold-1000` | 2530.9 | 1193.2 | 2000 | 908.2 | 2000 | 413.3 | 2392.0–2681.3 |
| `cache.consistency-check` | 1791.3 | 12.4 | 6 | 1763.7 | 4000 | 17.0 | 1583.0–1910.5 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
