# Benchmark: 9 tenant config in one query

- Date (UTC): 2026-12-01 06:09
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 9.5 | 4.7 | 3 | 0.0 | 0 | 5.1 | 8.1–18.3 |
| `editor.save-100` | 1045.9 | 379.8 | 600 | 57.2 | 100 | 607.1 | 949.9–1223.1 |
| `payments.page` | 4.3 | 2.9 | 3 | 0.0 | 0 | 1.1 | 3.3–6.3 |
| `payments.filter-status` | 2.8 | 2.3 | 3 | 0.0 | 0 | 0.5 | 2.7–3.2 |
| `payments.filter-provider-7d` | 3.2 | 2.6 | 3 | 0.0 | 0 | 0.6 | 3.0–5.2 |
| `payments.filter-reference` | 6.9 | 6.1 | 3 | 0.0 | 0 | 0.8 | 6.6–7.2 |
| `payments.page-400` | 3.4 | 2.8 | 3 | 0.0 | 0 | 0.6 | 3.0–6.7 |
| `cache.cold-1000` | 1753.7 | 670.5 | 1000 | 772.5 | 2000 | 304.6 | 1708.4–1785.9 |
| `cache.consistency-check` | 379.3 | 15.7 | 6 | 349.6 | 8 | 12.5 | 368.3–418.7 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400 (rows 9,976-10,000) via keyset cursor
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
