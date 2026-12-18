SELECT count(*)::int
FROM beacon.queries AS q
WHERE q.archived_time IS NULL AND q.mcp_tool_enabled AND q.mcp_tool_name IS NOT NULL
;
SELECT q.id AS "QueryId", q.name AS "Name", q.mcp_tool_name AS "ToolName", COALESCE(q.mcp_tool_description, q.description) AS "Description"
FROM beacon.queries AS q
WHERE q.archived_time IS NULL AND q.mcp_tool_enabled AND q.mcp_tool_name IS NOT NULL
ORDER BY q.mcp_tool_name, q.id
LIMIT @p1 OFFSET @p