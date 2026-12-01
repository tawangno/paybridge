# Benchmark: interleaved A/B runs (round 3)

- Date (UTC): 2026-12-01
- Method: the two builds run alternately against the same database within a few minutes. Build A comes
  from a git worktree at the older commit; build B is the change. Each line is one `tools/bench` run with
  `--runs 15`. The numbers are the medians the tool reports (Total, DB, Other), in ms.

## Reference prefix search: before keyset paging (`aabb5b5`) vs after (`16ce78e` and later)

`--only payments.filter-reference`

| Pair | Before keyset: total / DB | After keyset: total / DB |
|---|---|---|
| 1 | 7.3 / 5.4 | 7.4 / 5.9 |
| 2 | 7.2 / 5.4 | 8.2 / 5.8 |
| 3 | 6.9 / 5.2 | 7.6 / 5.7 |
| 4 | 6.8 / 5.2 | 7.5 / 5.5 |

The keyset version costs about 0.5 ms more (≈ 7 %), not the +2.4 ms that the separate runs of round 2
suggested.

## Editor list: all tenants (`8d38231`) vs at most 200 rendered (this change)

`--only editor.open` (1,000 tenants)

| Pair | All rendered: total / DB / other | Capped at 200: total / DB / other |
|---|---|---|
| 1 | 13.8 / 6.8 / 6.5 | 8.7 / 5.8 / 2.8 |
| 2 | 12.3 / 5.8 / 5.4 | 9.3 / 6.4 / 3.0 |
| 3 | 12.4 / 6.8 / 5.5 | 9.6 / 6.2 / 3.3 |

"Other" is mostly the component render. In a real browser (Edge, same data) the capped page has 200 rows in
the DOM, a 42,498-character document, the "showing the first 200 of 1000" note, and no console errors.
Searching for "Tenant 0950" finds and selects that tenant.
