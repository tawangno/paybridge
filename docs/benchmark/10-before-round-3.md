# Benchmark: 10 before round 3 (reseeded)

- Date (UTC): 2026-12-01 07:26
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 10.7 | 5.2 | 3 | 0.0 | 0 | 5.6 | 9.5–21.4 |
| `editor.save-100` | 1295.0 | 487.6 | 600 | 73.1 | 100 | 729.7 | 1233.2–1503.4 |
| `payments.page` | 5.4 | 3.9 | 3 | 0.0 | 0 | 1.5 | 4.9–5.9 |
| `payments.filter-status` | 11.5 | 10.6 | 3 | 0.0 | 0 | 0.9 | 10.6–11.8 |
| `payments.filter-provider-7d` | 11.2 | 10.3 | 3 | 0.0 | 0 | 0.9 | 10.8–12.3 |
| `payments.filter-reference` | 7.0 | 6.0 | 3 | 0.0 | 0 | 1.2 | 5.9–8.9 |
| `payments.page-400` | 4.9 | 3.9 | 3 | 0.0 | 0 | 0.9 | 4.3–5.0 |
| `cache.cold-1000` | 2588.4 | 945.7 | 1000 | 1163.9 | 2000 | 476.5 | 2408.3–2766.5 |
| `cache.consistency-check` | 390.4 | 12.0 | 6 | 351.5 | 8 | 19.8 | 381.5–428.6 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400 (rows 9,976-10,000) via keyset cursor
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
