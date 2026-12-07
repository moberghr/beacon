SELECT count(*)::int AS "Total", count(*) FILTER (WHERE m0.created_time >= @last7Days)::int AS "Last7d", count(*) FILTER (WHERE m0.created_time >= @last30Days)::int AS "Last30d", count(*) FILTER (WHERE m0.is_successful)::int AS "Successful"
FROM (
    SELECT m.created_time, m.is_successful, 1 AS "Key"
    FROM beacon.mcp_query_signals AS m
    WHERE m.project_id IS NOT NULL
) AS m0
GROUP BY m0."Key"
LIMIT 1
;
SELECT count(*) FILTER (WHERE m0.status IN (1, 3))::int AS "Approved", count(*) FILTER (WHERE m0.status = 0)::int AS "Pending", count(*) FILTER (WHERE m0.status = 2)::int AS "Rejected"
FROM (
    SELECT m.status, 1 AS "Key"
    FROM beacon.mcp_learned_patterns AS m
) AS m0
GROUP BY m0."Key"
LIMIT 1
;
SELECT count(*) FILTER (WHERE m0.status = 1)::int AS "Applied", count(*) FILTER (WHERE m0.status = 0)::int AS "Proposed"
FROM (
    SELECT m.status, 1 AS "Key"
    FROM beacon.mcp_documentation_patches AS m
) AS m0
GROUP BY m0."Key"
LIMIT 1
;
SELECT m.tables_used AS "Tables", count(*)::int AS "Total", count(*) FILTER (WHERE NOT (m.is_successful))::int AS "Errors"
FROM beacon.mcp_query_signals AS m
WHERE m.project_id IS NOT NULL AND m.tables_used IS NOT NULL
GROUP BY m.tables_used
HAVING count(*)::int >= 3
ORDER BY count(*) FILTER (WHERE NOT (m.is_successful))::int::double precision / count(*)::int::double precision DESC
LIMIT @p