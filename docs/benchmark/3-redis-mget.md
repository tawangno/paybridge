# Benchmark: 3 Redis MGET batches in consistency-check (pipeline)

- Date (UTC): 2026-11-30 16:03
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 9.8 | 4.9 | 3 | 0.0 | 0 | 4.6 | 8.3–19.9 |
| `editor.save-100` | 1175.4 | 393.5 | 600 | 59.0 | 100 | 695.2 | 1079.3–1310.3 |
| `payments.page` | 255.4 | 254.3 | 2 | 0.0 | 0 | 1.1 | 246.1–271.7 |
| `payments.filter-status` | 4.9 | 4.3 | 2 | 0.0 | 0 | 0.6 | 4.4–5.8 |
| `payments.filter-provider-7d` | 57.1 | 56.4 | 2 | 0.0 | 0 | 0.7 | 54.8–59.9 |
| `payments.filter-reference` | 46.6 | 45.7 | 2 | 0.0 | 0 | 0.8 | 44.4–51.2 |
| `payments.page-400` | 266.7 | 266.1 | 2 | 0.0 | 0 | 0.7 | 263.0–274.9 |
| `cache.cold-1000` | 2597.2 | 1202.9 | 2000 | 959.0 | 2000 | 435.4 | 2366.6–2968.0 |
| `cache.consistency-check` | 378.1 | 11.2 | 6 | 350.2 | 8 | 15.0 | 373.3–421.1 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
