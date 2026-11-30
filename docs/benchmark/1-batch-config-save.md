# Benchmark: 1 batch config save (N+1)

- Date (UTC): 2026-11-30 15:59
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 10.1 | 5.0 | 3 | 0.0 | 0 | 3.8 | 8.2–16.9 |
| `editor.save-100` | 1094.2 | 385.0 | 600 | 56.5 | 100 | 657.2 | 996.1–1314.5 |
| `payments.page` | 247.0 | 246.3 | 2 | 0.0 | 0 | 1.0 | 240.9–251.4 |
| `payments.filter-status` | 4.6 | 4.0 | 2 | 0.0 | 0 | 0.5 | 4.1–4.7 |
| `payments.filter-provider-7d` | 53.1 | 52.4 | 2 | 0.0 | 0 | 0.6 | 50.1–54.6 |
| `payments.filter-reference` | 47.5 | 46.6 | 2 | 0.0 | 0 | 0.8 | 46.3–51.1 |
| `payments.page-400` | 259.2 | 258.6 | 2 | 0.0 | 0 | 0.6 | 257.3–265.2 |
| `cache.cold-1000` | 2364.5 | 1120.4 | 2000 | 861.3 | 2000 | 382.7 | 2079.2–2573.6 |
| `cache.consistency-check` | 5842.2 | 3036.7 | 5001 | 1950.7 | 4000 | 859.6 | 5396.1–6082.6 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
