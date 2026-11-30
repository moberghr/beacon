namespace Beacon.MCP.Services;

/// <summary>
/// Per-request (scoped) note of the MCP client's <c>clientInfo</c> (name and version), taken from the request's server by
/// <see cref="McpProjectContextFilter"/> before any other tools/call filter or tool can audit the call: what the client sent
/// at <c>initialize</c> for a session client, or with the request itself (<c>_meta</c>) for a stateless one. Supplied by the
/// client and not verified; <see cref="McpAuditService"/> keeps a value on the audit row only when it is short and in a safe
/// character set. Empty outside an MCP request (the playground).
/// </summary>
internal sealed class McpCallClient
{
    public string? Name { get; set; }

    public string? Version { get; set; }
}
