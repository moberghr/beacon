using Beacon.Core.Data.Entities.Base;

namespace Beacon.Core.Data.Entities;

public class McpAuditLog : BaseEntity
{
    public int? UserId { get; set; }
    public required string Tool { get; set; }
    public string? Parameters { get; set; }

    public int? DataSourceId { get; set; }
    public int? ProjectId { get; set; }
    public int ExecutionTimeMs { get; set; }
    public int? ResultRowCount { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary><c>User</c> or <c>System</c> for a mapped JWT caller; null for API keys and cookie sessions.</summary>
    public string? CallerKind { get; set; }

    /// <summary>HMAC-SHA256 hex of the JWT caller's tenant and subject (never the raw oid or email).</summary>
    public string? CallerHash { get; set; }

    /// <summary>
    /// Minted by Beacon for every audited call (32 hex characters) and never taken from a request: the one identifier on
    /// the row, and on the audit log event, that a caller cannot choose. Null on rows written before it existed.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>W3C trace id (32 hex chars) of the activity current when the call was audited.</summary>
    public string? TraceId { get; set; }

    /// <summary>W3C span id (16 hex chars) of the activity current when the call was audited.</summary>
    public string? SpanId { get; set; }

    /// <summary>The <c>Mcp-Session-Id</c> transport header; null for stateless clients.</summary>
    public string? McpSessionId { get; set; }

    /// <summary>
    /// The upstream request id header named by <c>Beacon:Mcp:Audit:RequestIdHeader</c>, as the caller sent it (length-capped
    /// and limited to a safe character set). Supplied by the caller and not verified: <see cref="CorrelationId"/> is the
    /// identifier Beacon vouches for.
    /// </summary>
    public string? UpstreamRequestId { get; set; }

    /// <summary>The <c>api_key_id</c> claim of an API-key caller. No FK — the audit must outlive a deleted key.</summary>
    public int? ApiKeyId { get; set; }

    /// <summary>
    /// Keyed hash of the call's parameters as received, written whether or not the parameters themselves are retained, so
    /// two calls with the same input can be matched without keeping it.
    /// </summary>
    public string? ContentHash { get; set; }

    /// <summary>
    /// The configured system's name (<c>McpCaller.Name</c>) for a caller of kind <c>System</c>: a configuration name, not
    /// personal data. Always null for a user caller (the user is <see cref="UserId"/>), for API keys and cookie sessions, and
    /// on rows written before it existed.
    /// </summary>
    public string? CallerName { get; set; }

    /// <summary>
    /// The MCP client's <c>clientInfo</c> name: sent at <c>initialize</c> by a session client, or with each request by a
    /// stateless one. Supplied by the client and not verified, so sanitised as a caller-supplied header id is: kept only
    /// when it is at most 100 characters of ASCII letters, digits, spaces and <c>. _ : / @ + ( ) -</c>, otherwise dropped
    /// (null), never cut.
    /// </summary>
    public string? ClientName { get; set; }

    /// <summary>
    /// The MCP client's <c>clientInfo</c> version, as <see cref="ClientName"/>: supplied by the client and not verified;
    /// kept only when it is at most 50 characters of ASCII letters, digits and <c>. _ + -</c>, otherwise dropped (null).
    /// </summary>
    public string? ClientVersion { get; set; }

    /// <summary>
    /// The HTTP status a host endpoint tool's endpoint answered with, when it was dispatched and answered (a non-2xx answer
    /// included); null for a refused, timed-out or failed call and for every other tool.
    /// </summary>
    public int? HttpStatusCode { get; set; }

    /// <summary>The size in bytes of that answer's body, set with <see cref="HttpStatusCode"/>.</summary>
    public int? ResponseBytes { get; set; }

    /// <summary>
    /// The row's own id within the seal, unique across the table, so a sealed row cannot be copied into a second one. Null
    /// on rows written before rows were sealed.
    /// </summary>
    public Guid? AuditGuid { get; set; }

    /// <summary>
    /// Which field list the seal covers (<c>McpAuditSeal.CurrentVersion</c>), so a field added later is sealed without
    /// breaking the rows sealed before it. Null on rows written before rows were sealed.
    /// </summary>
    public int? SealVersion { get; set; }

    /// <summary>The id of the integrity key the row was sealed under (the security audit trail's key ids).</summary>
    public string? HmacKeyId { get; set; }

    /// <summary>
    /// The keyed HMAC-SHA256 over the row's fields and its statements, written when the row is saved
    /// (<c>McpAuditSeal</c>); null on rows written before rows were sealed.
    /// </summary>
    public string? Hmac { get; set; }

    /// <summary>
    /// The user, by <see cref="UserId"/>. The key sets it to null when the user row is deleted at the database (Beacon only
    /// archives users), which changes the sealed row: the verification then reports it as modified.
    /// </summary>
    public BeaconUser? User { get; set; }

    /// <summary>The statements the call ran on data sources; deleted with the row.</summary>
    public List<McpAuditStatement> Statements { get; set; } = new();
}
