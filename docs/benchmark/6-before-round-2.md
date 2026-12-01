# Benchmark: 6 before round 2 (current main)

- Date (UTC): 2026-12-01 05:58
- Machine: 32 logical CPUs, Microsoft Windows NT 10.0.26300.0, .NET 10.0.15
- Dataset: 1,000 tenants (tools/seed); runs per scenario: 7 after 1 warm-up, median reported
- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)

| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| `editor.open` | 14.3 | 6.3 | 3 | 0.0 | 0 | 8.3 | 12.6–33.6 |
| `editor.save-100` | 1135.7 | 375.4 | 600 | 60.7 | 100 | 699.5 | 980.4–1365.7 |
| `payments.page` | 19.5 | 18.3 | 3 | 0.0 | 0 | 1.2 | 19.1–20.8 |
| `payments.filter-status` | 5.2 | 4.5 | 3 | 0.0 | 0 | 0.7 | 4.9–6.1 |
| `payments.filter-provider-7d` | 3.8 | 3.1 | 3 | 0.0 | 0 | 0.7 | 3.6–5.0 |
| `payments.filter-reference` | 4.2 | 3.5 | 3 | 0.0 | 0 | 0.7 | 4.0–4.4 |
| `payments.page-400` | 24.9 | 24.1 | 3 | 0.0 | 0 | 0.8 | 24.1–27.1 |
| `cache.cold-1000` | 2362.1 | 1041.4 | 2000 | 901.5 | 2000 | 424.9 | 2309.3–2409.5 |
| `cache.consistency-check` | 416.9 | 52.1 | 6 | 350.6 | 8 | 15.2 | 374.0–422.2 |

- `editor.open`: Render the config editor (1,000 tenants in the list) and select one tenant
- `editor.save-100`: Edit and save the config of 100 tenants, one after another (as an operator would)
- `payments.page`: Render the Payments page (no filter, page 1 of 1,000,000)
- `payments.filter-status`: SearchTransactions status=Pending
- `payments.filter-provider-7d`: SearchTransactions provider=mockpay-b, last 7 days
- `payments.filter-reference`: SearchTransactions reference starts with SEED-0099
- `payments.page-400`: SearchTransactions page 400
- `cache.cold-1000`: Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)
- `cache.consistency-check`: consistency-check over a fully cached Redis (1,000 configs + their index keys)
