# ADR 0002 experiment: LINQ vs SQL function

- Date (UTC): 2026-11-30 16:09; 32 logical CPUs; .NET 10.0.15
- Query: latest 50 events of the busiest tenant in the last 30 days = payments ∪ payouts ∪ audit entries whose JSON says a channel was switched off
- Rows: LINQ 50, function 50; same rows in the same order: yes
- Wall time incl. materialisation, median of 7 after 1 warm-up: LINQ 19.47 ms, SQL function 18.66 ms, PL/pgSQL function 18.36 ms

## LINQ (EF Core generated SQL)

```sql
-- @tenant='019a2146-e081-7437-8312-0cb05aa32639'
-- @since='2026-10-31T16:09:43.3629161+00:00' (DbType = DateTime)
-- @prefix_startswith='019a2146-e081-7437-8312-0cb05aa32639/%'
-- @p='50'
SELECT u0."At", u0."Kind", u0."Reference", u0."Amount", u0."Detail"
FROM (
    SELECT p."CreatedAt" AS "At", 'payment' AS "Kind", p."Reference", p."Amount", p."Status"::text AS "Detail"
    FROM payments AS p
    WHERE p."TenantId" = @tenant AND p."CreatedAt" >= @since
    UNION ALL
    SELECT p0."CreatedAt" AS "At", 'payout' AS "Kind", p0."Reference", p0."Amount", p0."Status"::text AS "Detail"
    FROM payouts AS p0
    WHERE p0."TenantId" = @tenant AND p0."CreatedAt" >= @since
    UNION ALL
    SELECT a."At", 'channel-off' AS "Kind", substring(a."EntityId", 38) AS "Reference", NULL AS "Amount", a."NewValues" AS "Detail"
    FROM audit_logs AS a
    WHERE a."EntityId" LIKE @prefix_startswith AND a."At" >= @since AND a."NewValues" LIKE '%"IsEnabled":false%'
) AS u0
ORDER BY u0."At" DESC
LIMIT @p
```

```text
Limit (actual time=24.353..24.364 rows=50 loops=1)
  Buffers: shared hit=6203 read=3623
  ->  Sort (actual time=24.351..24.359 rows=50 loops=1)
        Sort Key: p."CreatedAt" DESC
        Sort Method: top-N heapsort  Memory: 34kB
        Buffers: shared hit=6203 read=3623
        ->  Append (actual time=9.811..23.436 rows=6250 loops=1)
              Buffers: shared hit=6203 read=3623
              ->  Bitmap Heap Scan on payments p (actual time=9.811..16.398 rows=5174 loops=1)
                    Recheck Cond: (("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid) AND ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone))
                    Heap Blocks: exact=4505
                    Buffers: shared hit=1918 read=3511
                    ->  BitmapAnd (actual time=9.396..9.397 rows=0 loops=1)
                          Buffers: shared read=924
                          ->  Bitmap Index Scan on "IX_payments_TenantId_Reference" (actual time=2.529..2.530 rows=31458 loops=1)
                                Index Cond: ("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid)
                                Buffers: shared read=343
                          ->  Bitmap Index Scan on "IX_payments_CreatedAt" (actual time=6.483..6.484 rows=165954 loops=1)
                                Index Cond: ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                                Buffers: shared read=581
              ->  Bitmap Heap Scan on payouts p0 (actual time=1.682..2.471 rows=1070 loops=1)
                    Recheck Cond: (("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid) AND ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone))
                    Heap Blocks: exact=941
                    Buffers: shared hit=1011 read=112
                    ->  BitmapAnd (actual time=1.614..1.614 rows=0 loops=1)
                          Buffers: shared hit=70 read=112
                          ->  Bitmap Index Scan on "IX_payouts_TenantId_Reference" (actual time=0.245..0.245 rows=6335 loops=1)
                                Index Cond: ("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid)
                                Buffers: shared hit=70
                          ->  Bitmap Index Scan on "IX_payouts_CreatedAt" (actual time=1.277..1.277 rows=33246 loops=1)
                                Index Cond: ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                                Buffers: shared read=112
              ->  Subquery Scan on "*SELECT* 3" (actual time=2.997..4.278 rows=6 loops=1)
                    Buffers: shared hit=3274
                    ->  Bitmap Heap Scan on audit_logs a (actual time=2.995..4.274 rows=6 loops=1)
                          Recheck Cond: ("At" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                          Filter: ((("EntityId")::text ~~ '019a2146-e081-7437-8312-0cb05aa32639/%'::text) AND ("NewValues" ~~ '%"IsEnabled":false%'::text))
                          Rows Removed by Filter: 16469
                          Heap Blocks: exact=3217
                          Buffers: shared hit=3274
                          ->  Bitmap Index Scan on "IX_audit_logs_At" (actual time=0.589..0.589 rows=16475 loops=1)
                                Index Cond: ("At" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                                Buffers: shared hit=57
Planning Time: 0.145 ms
Execution Time: 24.497 ms
```

## SQL function `bench.tenant_activity`

```text
Limit (actual time=16.498..16.508 rows=50 loops=1)
  Buffers: shared hit=9826
  ->  Sort (actual time=16.497..16.503 rows=50 loops=1)
        Sort Key: p."CreatedAt" DESC
        Sort Method: top-N heapsort  Memory: 34kB
        Buffers: shared hit=9826
        ->  Append (actual time=7.464..15.771 rows=6250 loops=1)
              Buffers: shared hit=9826
              ->  Bitmap Heap Scan on payments p (actual time=7.463..9.983 rows=5174 loops=1)
                    Recheck Cond: (("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid) AND ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone))
                    Heap Blocks: exact=4505
                    Buffers: shared hit=5429
                    ->  BitmapAnd (actual time=7.052..7.053 rows=0 loops=1)
                          Buffers: shared hit=924
                          ->  Bitmap Index Scan on "IX_payments_TenantId_Reference" (actual time=1.964..1.964 rows=31458 loops=1)
                                Index Cond: ("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid)
                                Buffers: shared hit=343
                          ->  Bitmap Index Scan on "IX_payments_CreatedAt" (actual time=4.702..4.702 rows=165954 loops=1)
                                Index Cond: ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                                Buffers: shared hit=581
              ->  Bitmap Heap Scan on payouts o (actual time=1.233..1.790 rows=1070 loops=1)
                    Recheck Cond: (("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid) AND ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone))
                    Heap Blocks: exact=941
                    Buffers: shared hit=1123
                    ->  BitmapAnd (actual time=1.164..1.164 rows=0 loops=1)
                          Buffers: shared hit=182
                          ->  Bitmap Index Scan on "IX_payouts_TenantId_Reference" (actual time=0.256..0.256 rows=6335 loops=1)
                                Index Cond: ("TenantId" = '019a2146-e081-7437-8312-0cb05aa32639'::uuid)
                                Buffers: shared hit=70
                          ->  Bitmap Index Scan on "IX_payouts_CreatedAt" (actual time=0.829..0.829 rows=33246 loops=1)
                                Index Cond: ("CreatedAt" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                                Buffers: shared hit=112
              ->  Bitmap Heap Scan on audit_logs a (actual time=2.734..3.757 rows=6 loops=1)
                    Recheck Cond: ("At" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                    Filter: ((("EntityId")::text ~~ '019a2146-e081-7437-8312-0cb05aa32639/%'::text) AND ((("NewValues")::jsonb ->> 'IsEnabled'::text) = 'false'::text))
                    Rows Removed by Filter: 16469
                    Heap Blocks: exact=3217
                    Buffers: shared hit=3274
                    ->  Bitmap Index Scan on "IX_audit_logs_At" (actual time=0.533..0.533 rows=16475 loops=1)
                          Index Cond: ("At" >= '2026-10-31 16:09:43.362916+00'::timestamp with time zone)
                          Buffers: shared hit=57
Planning Time: 0.271 ms
Execution Time: 16.657 ms
```

## PL/pgSQL function `bench.tenant_activity_plpgsql` (not inlinable)

```text
Function Scan on tenant_activity_plpgsql (actual time=41.031..41.033 rows=50 loops=1)
  Buffers: shared hit=9133 read=12678
Planning Time: 0.019 ms
Execution Time: 41.150 ms
```
