# Benchmark: 8 keyset paging on (CreatedAt, Id)

- Date (UTC): 2026-12-01 06:06
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 10.1 | 4.5 | 3 | 0.0 | 0 | 5.6 | 8.5–19.7 |
| `editor.save-100` | 1168.7 | 389.6 | 600 | 58.5 | 100 | 719.3 | 1027.1–1433.6 |
| `payments.page` | 4.1 | 3.1 | 3 | 0.0 | 0 | 1.0 | 3.4–5.1 |
| `payments.filter-status` | 3.0 | 2.5 | 3 | 0.0 | 0 | 0.5 | 2.8–3.5 |
| `payments.filter-provider-7d` | 3.1 | 2.6 | 3 | 0.0 | 0 | 0.5 | 2.9–3.3 |
| `payments.filter-reference` | 6.7 | 5.9 | 3 | 0.0 | 0 | 0.7 | 6.4–8.0 |
| `payments.page-400` | 2.9 | 2.4 | 3 | 0.0 | 0 | 0.5 | 2.8–3.2 |
| `cache.cold-1000` | 2320.1 | 1091.3 | 2000 | 854.1 | 2000 | 383.5 | 2219.7–2404.5 |
| `cache.consistency-check` | 374.5 | 9.7 | 6 | 349.6 | 8 | 14.9 | 371.4–414.8 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400 (rows 9,976-10,000) via keyset cursor
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
