-- Independent SQL implementation of the plant clock and OEE, used only to compute the eval's expected answers.
-- Created as temporary functions (pg_temp): nothing is written to the MES schema.
CREATE OR REPLACE FUNCTION pg_temp.yday() RETURNS timestamptz LANGUAGE sql STABLE AS $$
  SELECT date_trunc('day', simulated_now AT TIME ZONE 'UTC') AT TIME ZONE 'UTC' - interval '1 day' FROM plant_info
$$;

CREATE OR REPLACE FUNCTION pg_temp.oee(m text, f timestamptz, t0 timestamptz)
RETURNS TABLE (oee float8, availability float8, performance float8, quality float8, unplanned_min float8, scrap bigint)
LANGUAGE sql STABLE AS $$
  WITH p AS (SELECT f AS f, LEAST(t0, simulated_now) AS t, simulated_now AS now FROM plant_info),
  d AS (
    SELECT COALESCE(SUM(sec) FILTER (WHERE cat = 'Planned'), 0) AS planned_sec,
           COALESCE(SUM(sec) FILTER (WHERE cat <> 'Planned'), 0) AS unplanned_sec
    FROM (
      SELECT COALESCE(r.category, 'Unplanned') AS cat,
             GREATEST(0, EXTRACT(EPOCH FROM LEAST(COALESCE(e."end", p.now), p.t) - GREATEST(e.start, p.f))) AS sec
      FROM downtime_events e LEFT JOIN downtime_reasons r ON r.code = e.reason_code CROSS JOIN p
      WHERE e.machine_code = m) x),
  q AS (SELECT COALESCE(SUM(good_qty), 0)::float8 AS g, COALESCE(SUM(scrap_qty), 0) AS s
        FROM production_records, p WHERE machine_code = m AND start >= p.f AND start < p.t),
  k AS (SELECT EXTRACT(EPOCH FROM p.t - p.f) - d.planned_sec AS planned, d.unplanned_sec, q.g, q.s, mc.ideal_cycle_time_seconds AS ict
        FROM p, d, q, machines mc WHERE mc.code = m)
  SELECT a * pf * qu, a, pf, qu, unplanned_sec / 60, s
  FROM (SELECT (planned - unplanned_sec) / NULLIF(planned, 0) AS a,
               ict * (g + s) / NULLIF(planned - unplanned_sec, 0) AS pf,
               g / NULLIF(g + s, 0) AS qu, unplanned_sec, s FROM k) z
$$;
