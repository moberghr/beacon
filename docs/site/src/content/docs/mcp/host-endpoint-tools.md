---
title: Host Endpoint Tools
description: Expose selected endpoints of the host application as MCP tools (read-only by default, write tools behind an explicit opt-in) invoked in-process as the caller through the endpoint's own model binding, filters and authorization policies.
---

A host application already has endpoints that answer the questions an agent asks: a back-office grid of a
customer's loans, a lookup by id. `AddHostEndpointTools` turns the endpoints you mark into MCP tools. Each call runs
**in-process, through the endpoint's real pipeline** (model binding, action filters, authorization policies), as a
host identity built for the MCP caller, never as Beacon, and never with the caller's own token.

Every exposed endpoint **declares** whether it is read-only; Beacon never infers it from the HTTP verb, because
back offices read over POST (Kendo grids, `[FromForm]` filters). A read-only endpoint on any verb other than GET or
HEAD is named in a startup Warning; set `AllowReadOnlyPost = false` to expose read-only tools on GET and HEAD only.
By default only read-only endpoints are exposed; endpoints that
change data become tools only when the host opts in with `AllowWriteTools` (see [Write tools](#write-tools)).

## Quick start

```csharp
builder.Services.AddBeaconMcp()
    .AddHostEndpointTools(o =>
    {
        o.ProjectName = "Back Office";                 // the tools belong to this Beacon project
        o.MaxResponseBytes = 1_048_576;                // default 1 MiB
        o.NamedToolLimit = 20;                         // above this: search_api + call_api
        o.RequestTimeout = TimeSpan.FromSeconds(30);   // default 30 s
        o.MaxConcurrentCalls = 64;                     // default 64 calls in flight in total
        o.MaxConcurrentCallsPerCaller = 16;            // default 16 per MCP caller
        o.QueueWait = TimeSpan.FromSeconds(5);         // how long a call over a limit waits before it is refused
        // o.AllowReadOnlyPost = false;              // default true; false: read-only tools on GET/HEAD only
        // o.TrustedAuthenticationSchemes = ["..."];   // default none; see "Authentication schemes" below
        // o.AllowWriteTools = true;                   // default false; see "Write tools" below
        // o.DescriptionNote = tool => "...";          // default Beacon's note; see "Description" below
    });
```

`ProjectName` names the **host project**, the same one `ExposeDbContext` and `ExposeDocs` use. Beacon finds it by
its host key (`Project.HostManagedKey = host:{name, lower-cased}`), never by its display name, so a project a Beacon
user creates with the same name never gets the tools (see [Host documentation](/mcp/host-docs/#the-host-project)).
The tools appear once the host has run `SyncBeaconHostAsync` and the project exists.

Mark a controller action:

```csharp
[HttpPost]
[Authorize]                                           // required: [Permission] is a filter, not authorization metadata
[Permission(AdminPermission.ViewLoans)]               // the host's own filter: runs in the action pipeline (needs a dispatch middleware, below)
[BeaconTool("customer_loans", Description = "Loans of one customer, newest first.", ReadOnly = true)]
public IActionResult CustomerLoans([DataSourceRequest] DataSourceRequest request, int customerId)
{
    // ...
    return Json(loans.ToDataSourceResult(request));
}
```

Or a minimal API endpoint:

```csharp
app.MapGet("/api/loans/{id:int}", (int id, LoanService loans) => loans.Find(id))
    .RequireAuthorization("ViewLoans")
    .WithBeaconTool("loan_by_id", "One loan by id.", readOnly: true);
```

Or a handler class whose framework copies class attributes into its endpoint's metadata, such as a
[Moberg Warp](https://moberghr.github.io/warp/) handler with a `[WarpHttp*]` route:

```csharp
[Authorize]
[BeaconTool("my_assets", Description = "The signed-in user's assets, newest first.", ReadOnly = true)]
[WarpHttpGet("/api/my/assets")]
public sealed class ListMyAssetsQueryHandler(AppDbContext db) : IRequestHandler<ListMyAssetsQuery, IReadOnlyList<AssetListItem>>
{
    // ...
}
```

On an MVC controller class `[BeaconTool]` is refused at startup: it would mark every action under one name, so it goes
on the action.

The tool is exposed as `api_customer_loans` (or `api_loan_by_id`, `api_my_assets`).

The endpoint must carry authorization metadata (`[Authorize]` on the action or controller, a policy, or
`[AllowAnonymous]`), or the host must have a fallback authorization policy; otherwise startup refuses it. A
permission check implemented as a filter (like the `[Permission]` filter above) is not metadata. A host that has
neither `[Authorize]` on its controllers nor a fallback policy puts `[Authorize]` on every exposed action, next to
`[BeaconTool]` and its own permission filter, as above.

An exposed endpoint whose only requirement is an authenticated user (`[Authorize]` or `RequireAuthorization()` with
no policy or roles, under the default policy, or a fallback policy that only requires authentication) is logged as a
startup **Warning** naming it: every mapped MCP caller of the project can call it. It is still exposed, since a
permission filter like `[Permission]` may check the rest; give it a policy or roles if nothing does. A tool that binds
an argument from the caller ([Arguments the caller fills](#arguments-the-caller-fills)) is the self-service pattern
and is not warned.

### Authentication schemes

Beacon authorizes the dispatched call against the host principal it built for the MCP caller; it never runs an
authentication handler. A policy that names **authentication schemes** (`[Authorize(AuthenticationSchemes = "StepUp")]`,
`new AuthorizationPolicyBuilder("PartnerApi")`, a default or fallback policy with schemes) would therefore be
evaluated as if that scheme had authenticated the caller: a step-up or MFA scheme would be bypassed. So an exposed
endpoint whose combined policy names any scheme **fails startup**, naming the endpoint and the schemes, unless the
host lists each scheme in `TrustedAuthenticationSchemes`:

```csharp
.AddHostEndpointTools(o =>
{
    o.ProjectName = "Back Office";
    o.TrustedAuthenticationSchemes = ["Cookies"];      // only if the MCP caller is an acceptable stand-in for it
});
```

List a scheme only when an authorized MCP caller really should count as authenticated by it. Never list a step-up,
MFA or partner scheme.

## What gets exposed

- Only endpoints carrying `[BeaconTool]` / `.WithBeaconTool(...)`. Everything else is invisible.
- The name must match `^[a-z][a-z0-9_]{2,47}$` and be unique. `ReadOnly` must be declared: a missing flag **fails
  startup** with a message naming the endpoint, and so does `ReadOnly = false` unless `AllowWriteTools` is on (see
  [Write tools](#write-tools)). So do bad or duplicate names, `Destructive = true` on a read-only tool, file-upload parameters,
  `[AsParameters]`, an endpoint with no authorization at all, and an endpoint whose policy names an authentication
  scheme that is not in `TrustedAuthenticationSchemes` (see above).
- `ReadOnly = true` on a verb other than GET or HEAD (GET is used when the endpoint takes several verbs) logs a
  startup Warning naming the endpoint. With `AllowReadOnlyPost` on (the default) it is still exposed; with it off it
  is not. A read-only endpoint on PUT, PATCH or DELETE most likely changes data: declare it a write tool.
- Each tool name has one owner, checked once the pipeline is built. A name the saved-query tools (`q_<name>`,
  `search_saved_queries`, `run_saved_query`, while saved-query tools are served) and the endpoint tools (the `api_<name>`
  tools discovered, or `search_api` / `call_api` in catalog mode) both claim **fails startup**, naming it. An attribute
  tool the host adds with such a name only logs a warning: calls to that name reach the attribute tool. In `tools/list`
  the saved-query tools come before the endpoint tools (`AddBeaconMcp()` first, then `AddHostEndpointTools`).
- Endpoints are discovered when the host's pipeline is built (they do not exist at DI time), from the
  `EndpointDataSource`. Parameters come from **ApiExplorer** when it describes the endpoint (`[ApiController]`
  controllers, or `AddEndpointsApiExplorer()` for minimal APIs), otherwise from the action's parameters and binding
  attributes. Swagger / Swashbuckle is never needed.
- **Description**: the attribute's `Description`, else the action's XML doc `<summary>` (enable
  `GenerateDocumentationFile`; `<param>` docs describe the arguments), else the endpoint's summary/description
  metadata, else a generic "Calls POST /route" line. Every description ends with a note naming the method and route
  and saying the tool runs with the caller's host permissions (a write tool's also says it changes data and is to be
  called only when the user asked). When the endpoints run with less than the caller's own permissions, or you word it
  otherwise, set `DescriptionNote`: it gets each tool's name, method, route and `ReadOnly` flag and returns the note,
  `null` or an empty string ends the description at the summary, and `tool.DefaultNote` is Beacon's own text:

  ```csharp
  o.DescriptionNote = tool => tool.ReadOnly
      ? $"Self-service endpoint {tool.HttpMethod} {tool.Route}: it sees only your own records."
      : tool.DefaultNote;
  ```
- **Title**: `Title = "My leave requests"` on the attribute (or `new BeaconToolMetadata(...) { Title = ... }` passed to
  `.WithBeaconTool(metadata)`) is the name a client shows a person for the tool, MCP's `title`. Without it the client
  shows the tool's name.

### Arguments

| Bound from | Tool argument |
| --- | --- |
| Route | one argument per route value, required unless optional in the template; URL-encoded into the path |
| Query / form, simple types | one argument per value; collections as arrays (sent as repeated keys) |
| Query / form, a model (`[FromForm] LoanFilter filter`, or an unannotated model on a plain MVC controller) | flattened: one argument per property (`CustomerId`, `Period.From`, up to 3 levels); collections of objects are skipped |
| `[FromBody]` | one argument named after the parameter, its schema from `System.Text.Json`'s `JsonSchemaExporter` |
| `[FromHeader]` | one argument named after the header. `Authorization`, `Cookie`, `Host`, content and framing headers (`Transfer-Encoding`), forwarding headers (`Forwarded`, `X-Forwarded-*`) and `X-HTTP-Method-Override` are refused; a value with a control character (a line break) is refused as invalid arguments |
| A custom model binder (Kendo's `[DataSourceRequest]`) | one object argument whose members are sent as raw fields: `{ "page": 1, "pageSize": 20, "sort": "CreatedDate-desc" }` |
| `CancellationToken`, `HttpContext`, `[FromServices]`, DI-injected minimal API parameters | not arguments |

Unknown and missing required arguments are rejected before anything is dispatched.

Say what each argument means where it is declared. Beacon reads, in this order: `[Display(Description = ...)]` (MVC
model metadata), `[Description("...")]` on the parameter or the property, the action's `<param>` XML doc, the property's
`<summary>` XML doc. `[Description]` works everywhere, including a minimal API's `[AsParameters]` model, a Moberg Warp
request record and the properties of a JSON body, and needs no XML documentation file.

An enum-typed value is listed with its names. For a string or number that takes a few fixed values, put
`[AllowedValues("Mine", "All")]` on the parameter or property: the argument's schema then carries them as `enum`, so an
agent picks one instead of guessing. The endpoint's type and binding do not change, and Beacon does not check the value
itself; your endpoint still does.

### Arguments the caller fills

An agent does not know the person's id in your application, so an endpoint that takes it (`/api/my/assets?userId=…`, a
body with `RequestingUserId`) would otherwise need "leave it out, or pass 0, to mean me" logic. Bind such an argument to
the caller instead:

```csharp
builder.Services.AddBeaconMcp()
    .AddHostEndpointTools(x =>
    {
        x.ProjectName = "Shop";
        x.BindFromCaller("userId", "shop_user_id");           // a claim of the host principal the call runs as
        x.BindFromCaller("requestingUserId", "shop_user_id");
    });
```

On every tool, a route, query, header or form value with that name (compared ignoring case), or a top-level property of
its JSON body, is left out of the input schema and of its required list, and the call carries the caller's value — a body
property written as the type its schema declares. An agent that sends a bound name anyway — as an argument, as a raw field
of a custom-binder model, or as a body property in any casing — is refused, on every tool, since a custom binder or a
dictionary could still read it. A principal without a value refuses the call, and a bound name that no tool takes is
warned at startup (most likely a typo). A `Func<ClaimsPrincipal, string?>` overload reads the value any other way. Your
endpoint still checks ownership as it does for the browser.

### Named tools or a catalog

Up to `NamedToolLimit` tools, each is its own MCP tool. Above it, agents get two tools instead, so a large host does
not flood the tool list: `search_api` (keywords → matching tools with their input schemas) and `call_api` (a name
plus arguments). Read-only tools carry `readOnlyHint = true`, `destructiveHint = false`, `idempotentHint = true`,
`openWorldHint = false`; write tools carry the hints in [Write tools](#write-tools). `search_api` is always read-only.
`call_api` is read-only only while every tool it can reach for this caller is; once it can reach a write tool it
carries `readOnlyHint = false` (and `destructiveHint = true` if any of them is destructive), so clients confirm every
`call_api` call. Each `search_api` result carries `read_only` (and, for a write tool, `destructive` and `idempotent`).
`call_api` refuses (and audits) a `name` that is not a string or `arguments` that are not a JSON object (a string
holding JSON, an array, a number) with an `Invalid arguments:` error; it never runs the tool without the arguments it
was sent. `arguments` left out or `null` means none.

`search_api` matches its keywords against tool names first, then argument names and routes, then descriptions. Every
result lists the tool's arguments on one line (`id (required), include, request {nameContains, take}`); only the best
three carry the full input schema, or all of them with `include_schema: true`. An empty query lists every tool by
name, first description line and arguments, without schemas. `get_context` lists each tool's arguments the same way.
The eight built-in tools are unaffected.

### Seeing the tools in Beacon

**MCP → MCP Overview** (`/mcp-overview`) shows a SecurityAdmin or an Admin, in its host endpoint tools section, every endpoint the host exposes: the
tool name, its HTTP method and route, whether it is read-only or writes, and its arguments with where each is sent.
The section also says whether agents get named tools or the catalog, and lists the startup
warnings about marked endpoints (a read-only tool on another verb than GET or HEAD, exposed or left out as
`AllowReadOnlyPost` says). It reads `GET /beacon/api/mcp/host-tools`, which answers `enabled: false` when the host exposes none.
The list is not filtered by caller: it shows what the host exposes, not what one agent may call.

## Write tools

A host can let agents change data through its own endpoints: an HR app letting a user book or withdraw their own
leave from Claude Desktop. This is off unless the host opts in, and each endpoint still declares itself:

```csharp
.AddHostEndpointTools(o =>
{
    o.ProjectName = "Employee Portal";
    o.AllowWriteTools = true;                          // without it, ReadOnly = false fails startup
});

[HttpPost("leave")]
[Authorize(Policy = "Employee")]
[BeaconTool("book_leave", Description = "Book leave for yourself.", ReadOnly = false)]
public IActionResult BookLeave([FromBody] BookLeaveRequest request) { ... }

[HttpDelete("leave/{id:int}")]
[Authorize(Policy = "Employee")]
[BeaconTool("withdraw_leave", Description = "Withdraw one of your leave requests.",
    ReadOnly = false, Destructive = true, Idempotent = true)]
public IActionResult WithdrawLeave(int id) { ... }

// Minimal API: .WithBeaconTool("withdraw_leave", "...", readOnly: false, destructive: true, idempotent: true)
```

- **Opt-in.** `AllowWriteTools` (default `false`) is the host-level switch. `ReadOnly` must still be declared on every
  endpoint; Beacon never infers it from the verb, in either direction.
- **Annotations.** A write tool carries `readOnlyHint = false`, `destructiveHint = Destructive` (default `false`),
  `idempotentHint = Idempotent` (default `false`) and `openWorldHint = false`. Declare `Destructive = true` for an
  endpoint that deletes or irreversibly overwrites data. Its description says it changes data and should be called
  only when the user asked for the change.
- **Confirmation is the client's.** `readOnlyHint = false` is what makes MCP clients (Claude Desktop, Claude Code) ask
  the user before running the tool. Beacon does not add its own confirmation step: MCP elicitation is not used for
  write tools, so a client that auto-approves tools runs them without asking.
- **User callers only.** A write tool is listed to, and runs for, a mapped Entra **user** caller only. A **system**
  caller (an app-only token or service user) never sees write tools (not in the tool list, not in `search_api`) 
  and a call to one is refused with `Forbidden: api_<name> changes data in the host application, and write tools run
  only for a signed-in user; a system caller cannot call them.`, whatever `HostClaims` it holds. A system identity
  acts with standing permissions and has no person who asked for the change and no client to confirm it. API-key
  callers cannot call any endpoint tool.
- **The endpoint is the authority.** Beacon checks the caller, the project and the endpoint's authorization policy,
  exactly as for reads, and adds nothing else. The endpoint must do its own input validation, business rules and
  record-level authorization ("only your own leave") against the host principal your `IMcpHostPrincipalFactory`
  builds: treat a tool call like any other request from that user. Antiforgery passes the same way as for reads
  (see [Antiforgery](#antiforgery)), so it is not a defence here.
- **No answer is not "nothing happened".** A write call that times out, is cancelled after dispatch, fails without
  the endpoint's answer or answers past `MaxResponseBytes` may still have committed (an endpoint that ignores
  `RequestAborted` keeps running). Its error ends with `The change may have been applied: check the host application
  before you retry.`, and its audit row carries the same wording, so an agent does not repeat a non-idempotent write
  blindly. A read tool's errors are unchanged.
- **Audit.** Write calls are audited under the tool name `api_<name>:write` (see [Audit and privacy](#audit-and-privacy)).

`IBeaconToolMetadata.Destructive` and `Idempotent` are default interface members: a host's own implementation of the
interface keeps compiling and behaves as `false` for both.

## Who the call runs as

Endpoint tools need a **mapped MCP caller**, an Entra user or system identity from
[Entra ID callers](/mcp/entra-callers/), configured for the tools' project and allowed to read it by its
[project access](/security/authorization/#project-access): a user caller reaches a restricted project only while its
Beacon user is a member (see [What a caller reaches](/mcp/entra-callers/#what-a-caller-reaches)). API-key
callers and callers outside the project neither see nor can call them (fail closed); neither can anyone while the
project does not exist.

`IMcpHostPrincipalFactory` builds the host principal from the caller:

- **System caller** → identity `BeaconMcpSystem` with the caller's configured `HostClaims` plus its name.
- **User caller** → identity `BeaconMcpUser` with name, email, preferred username and object id copied from the
  MCP principal, plus the `HostClaims` the caller mapper assigned: with the configured mapper, those
  [`Users:HostClaimMappings`](#host-permissions-from-entra-roles-and-groups) lists for the caller's app roles and
  groups, and none by default. So the default gives a user **no host permissions**, and deliberately does **not**
  copy Entra `roles` or `groups`: a host role that happens to share a name (`Admin`) would otherwise be granted
  implicitly. Map users to host permissions in that setting or in your own factory. The name, email and preferred username are **display data**: Entra lets a tenant change them,
  and a guest's email comes from its home tenant, so never map a user to host permissions by one of them. Use the
  object id (`oid`) together with the tenant id (`tid`).
- `null` → the call is refused.

### Host permissions from Entra roles and groups

When the host's authorization follows Entra app roles or groups, state the mapping in configuration. No custom
caller mapper or principal factory is needed:

```jsonc
"Beacon": { "Mcp": { "Callers": { "Users": {
  "HostClaimMappings": {
    "ServiceDesk.Agent":   [ { "Type": "http://schemas.microsoft.com/ws/2008/06/identity/claims/role", "Value": "Agent" } ],
    "ServiceDesk.Manager": [ { "Type": "http://schemas.microsoft.com/ws/2008/06/identity/claims/role", "Value": "Manager" } ],
    "<group-object-id>":   [ { "Type": "permission", "Value": "ViewLoans" } ]
  }
} } } }
```

- A key is an Entra **app role value** or a **group object id**, matched without regard to case. A user caller whose
  token holds it gets the claims listed under it; several matching keys are added together, without duplicates.
- Nothing is copied implicitly: a role or group that is not a key grants nothing, and an empty map (the default)
  behaves as before. System callers are unaffected; they keep `Systems[]:HostClaims`.
- The role claim type above is `ClaimTypes.Role`, which is what `[Authorize(Roles = "Agent")]` and
  `RequireRole("Agent")` read on the default principal. Write tools are authorized the same way.
- The claims are for the host's own policies. Beacon reads none of them: a caller's Beacon role and project access
  are unchanged.
- They are taken from the token on every call, so a role removed in Entra stops granting once the caller presents a
  new token. A token issued earlier keeps them until it expires.
- Startup refuses an empty key, a claim without a `Type`, a claim type Beacon mints itself (`allowed_projects`,
  `scope`, `auth_method`, `api_key_id`, `api_key_name`, `username`, `caller_*`, `beacon:*`) and one that identifies
  the caller (the name identifier, `sub`, `oid`). To run a call as one of the host's own users, use
  `IMcpHostUserResolver` or your own factory.
- A key cannot contain `:`, the configuration path separator: such an entry fails startup. Set it in code with
  `PostConfigure<McpCallerOptions>(x => x.Users.HostClaimMappings["Tickets:Agent"] = [...])`, which is also how a
  host that configures in code sets the whole map.
- Prefer app roles over groups. Entra leaves the `groups` claim out of the token of a user in too many groups; such a
  caller matches no group key and gets `Forbidden.`. Beacon logs that once an hour per caller, at Information.
- At startup Beacon logs each key with the number of claims it grants, and a Warning when the map is set but not in
  force (user callers off, or the host registered its own `IMcpCallerMapper`).

### Host permissions from the host's own user store

A host whose permissions live in its own user store registers its own factory. The example below maps the Entra user
to the host's admin user and its `AdminPermission` set. The host's permission claim is `HostClaimTypes.Permission`
(`http://schemas.example.com/claims/permission`) and its value is the permission's **integer** value
(`AdminPermission.ViewLoans.ToValueString()` → `"1007"`), which is what the host's `Identity.HasPermission` compares
against. The admin lookup is a **placeholder**: use whatever service the host already has for loading an active
admin and their permissions (it stores the Entra tenant id and object id on the admin record):

```csharp
builder.Services.AddSingleton<IMcpHostPrincipalFactory, HostPrincipalFactory>();

internal sealed class HostPrincipalFactory(IServiceScopeFactory scopes) : IMcpHostPrincipalFactory
{
    public async Task<ClaimsPrincipal?> CreateAsync(McpCaller caller, ClaimsPrincipal mcpPrincipal, CancellationToken ct)
    {
        if (caller.Kind == McpCallerKind.System)
        {
            // HostClaims come from Beacon:Mcp:Callers:Systems[*]:HostClaims: keep the set minimal.
            return new ClaimsPrincipal(new ClaimsIdentity(caller.HostClaims, "BeaconMcpSystem"));
        }

        // Key the lookup on the immutable object id (and the tenant id), never on email, UPN or preferred username.
        var objectId = mcpPrincipal.FindFirst("oid")?.Value;
        var tenantId = mcpPrincipal.FindFirst("tid")?.Value;
        await using var scope = scopes.CreateAsyncScope();
        // PLACEHOLDER: your own lookup of an active admin user and their AdminPermission set.
        var admins = scope.ServiceProvider.GetRequiredService<IYourAdminLookup>();
        var admin = objectId == null || tenantId == null
            ? null
            : await admins.FindActiveAdminByEntraIdAsync(tenantId, objectId, ct);
        if (admin == null)
        {
            return null;                               // not an admin: refused
        }

        var claims = admin.Permissions                 // IEnumerable<AdminPermission>
            .Select(x => new Claim(HostClaimTypes.Permission, x.ToValueString()))
            .Append(new Claim(ClaimTypes.Name, admin.UserName));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "BeaconMcpUser"));
    }
}
```

System identity host claims, in configuration (the value is the integer `AdminPermission` value; `1007` is
`ViewLoans`):

```json
"Beacon": { "Mcp": { "Callers": { "Systems": [ {
  "Name": "routine-runner",
  "ClientId": "<routine-runner-app-client-id>",
  "ProjectIds": [ 3 ],
  "HostClaims": [ { "Type": "http://schemas.example.com/claims/permission", "Value": "1007" } ]
} ] } } }
```

## How a call is dispatched

1. The caller, project and arguments are checked; the host principal is built.
   The call then takes a slot: at most `MaxConcurrentCallsPerCaller` calls per MCP caller and `MaxConcurrentCalls`
   in total are in flight. A call past either limit waits up to `QueueWait` (5 s) for a slot, then is refused ("Too many host endpoint
   calls are in progress; retry shortly.") and audited. The slot is held until the endpoint really ends, so an
   endpoint that ignores its `RequestAborted` token keeps it after a timeout.
2. A **new DI scope** and a new `HttpContext` are created. The request carries the method, the route filled from the
   endpoint's route pattern, the query string, the declared headers only, and a JSON or
   `application/x-www-form-urlencoded` body. **Nothing of the MCP request is forwarded**: no `Authorization` header,
   no cookies, no connection info. It also sends an `Accept` header preferring JSON (`application/json, text/plain;q=0.9, */*;q=0.1`) and `X-Requested-With: XMLHttpRequest`.
3. The endpoint and route values are set as routing would set them, and checked as routing would check them first:
   a value that fails the route's constraints (`{id:int}`, `{slug:regex(...)}`, a custom `IRouteConstraint`,
   evaluated without an `HttpContext`), a `/` in a single-segment value, or a `.` or `..` segment in any route value
   is refused as invalid arguments before anything runs.
4. **Authorization** runs before the endpoint, exactly as the authorization middleware would, against the host
   principal: the endpoint's `[Authorize]` / policy / requirement metadata combined through the host's
   `IAuthorizationPolicyProvider`, evaluated with `IPolicyEvaluator`. `[AllowAnonymous]` is honoured. No
   authentication handler runs, which is why a policy naming an untrusted scheme is refused at startup (see
   [Authentication schemes](#authentication-schemes)). An endpoint
   without authorization metadata falls back to the host's `FallbackPolicy`; with no fallback policy either it is
   refused at startup (and at dispatch). A denial is the tool error `Forbidden.` with no detail. An endpoint marked
   `[AllowAnonymous]` is exposable and runs without an authorization check: the host itself declared it public, so
   exposing it to an authorized MCP caller grants nothing new.
5. The middleware you registered on the tool options (`UseMiddleware`, `Use`) runs, then the registered
   `IHostEndpointDispatchMiddleware` chain, each in registration order, around the endpoint (see below).
6. The endpoint's `RequestDelegate` runs; for MVC that is the whole action pipeline: model binding, validation,
   authorization/action/exception filters, the result.
7. The response is captured into a buffer capped at `MaxResponseBytes`; the request is aborted after
   `RequestTimeout` or when the MCP call is cancelled. Aborting signals `RequestAborted`; an endpoint that ignores it
   keeps running, with its DI scope and its call slot, until it ends, so slow endpoints that do not flow their
   cancellation token are bounded by the concurrency limits, not by the timeout.

Host code that reads `IHttpContextAccessor` sees the dispatched request. The dispatch runs in its own execution
context, so the MCP request's context (and the audit identity) is untouched.

### Your own middleware on a dispatched call

The host's request pipeline does not run for a dispatched call, but you can name the middleware that should. Register
it on the tool options, as you would on the app:

```csharp
builder.Services.AddHostEndpointTools(x =>
{
    x.ProjectName = "Admin";
    x.UseMiddleware<TenantMiddleware>();                 // the class your app already uses
    x.Use(async (context, next) =>                        // or an inline step
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hr-HR");
        await next(context);
    });
    x.AddRequestHeader("X-Access-Reason", y => $"MCP {y.Tool.Name}");
});
```

- A convention-based middleware is built once at startup (a constructor that cannot be satisfied fails startup); an
  `IMiddleware` is resolved from the call's scope. Scoped `InvokeAsync` parameters come from the call's scope too.
- Order: Beacon's authorization check, then your middleware in registration order, then the
  `IHostEndpointDispatchMiddleware` chain, then the endpoint. Your `IExceptionHandler`s wrap all of it.
- Authorization runs **first**. A policy handler does not see state your middleware sets (a tenant pin, an
  `AsyncLocal`); a header set with `AddRequestHeader` is on the request before the check, so a handler can read that.
- The request is synthetic: it carries nothing of the MCP request (no `Authorization` header, no cookies, no
  connection info, host `localhost`). `Response.OnStarting` and `OnCompleted` callbacks do not fire on it, so a
  middleware that adds headers, commits or audits in such a callback does nothing here.
- A middleware cannot change who the call runs as. `UseMiddleware<AuthenticationMiddleware>()`,
  `UseMiddleware<AuthorizationMiddleware>()` and their subclasses fail at registration. After your middleware, and
  again right before the endpoint runs (after the `IHostEndpointDispatchMiddleware` chain), Beacon compares the
  request with the one it authorized: another `HttpContext`, another `User`, an identity or a claim added or removed
  in place, a claim's value type, an identity's label or name or role claim type changed, another `RequestServices`,
  another endpoint or changed route values refuse the call (`Refused by the host application.`, audited, one Warning
  naming the tool). Decide the principal in `IMcpHostPrincipalFactory`, not in middleware. Beacon cannot inspect an
  inline `Use(...)` step at startup, so for it that comparison is the only check.
- Authorization judged the request as Beacon built it. Do not rewrite the path, query or body in a middleware: the
  endpoint would run on values a resource-based policy never saw (route values are compared, see above).
- A middleware that does not call `next` refuses the call, whatever it wrote to the response. One that throws fails
  the call with the generic error, also when an `IExceptionHandler` takes the exception: the endpoint never ran, so
  the handler's response is not passed on. One that calls `next` twice runs the endpoint once and keeps that result
  (a Warning names the tool). One that starts `next` and returns without awaiting it does not end the call: the
  call, its scope and its slot last until what it started has ended, and the result is the endpoint's; a `next`
  started after the call ended (timed out, say) does not run. What a middleware writes counts toward
  `MaxResponseBytes`, and one that never returns ends at `RequestTimeout` and holds its call slot until it does return.

`AddRequestHeader(name, value)` sets a header on every dispatched request. The function receives the MCP caller, the
host principal the call runs as and the tool, and runs once per call; `null` leaves the header out. `Authorization`,
`Proxy-Authorization`, `Cookie`, `Host`, `Content-Type`, `Content-Length`, `Transfer-Encoding`, `Forwarded`,
`X-Forwarded-*` and `X-HTTP-Method-Override` are refused at registration. Startup
fails when the name is your antiforgery header or a header argument of an exposed tool (also one bound with
`BindFromCaller`): set a header one way only. A value with control characters, or a function that throws, fails the
call before the endpoint runs.

### Host middleware and ambient state: dispatch middleware

The host's **request pipeline does not run** on dispatch: only the middleware you registered above and the endpoint's
own pipeline. When the endpoint depends on ambient state and you need the MCP caller to set it, register an
`IHostEndpointDispatchMiddleware` (namespace `Beacon.Core.HostEndpoints`, shipped in
`Moberg.Beacon.MCP`):

```csharp
Task InvokeAsync(HttpContext syntheticContext, McpCaller caller, Func<Task> next, CancellationToken cancellationToken);
```

Registered middlewares are chained in registration order, with the endpoint's request delegate as the innermost
`next`. The chain starts after `User`, `RequestServices`, the endpoint and route values are set and after Beacon's
authorization check. As in ASP.NET Core middleware, ambient state set before `await next()`
(`Thread.CurrentPrincipal`, an `AsyncLocal`) is visible to the endpoint and its filters; async work before it is
fine. A middleware that does not call `next` refuses the call; one that throws fails it. Both return a generic tool
error and are audited. Right before the endpoint the request is compared with the one authorized, as for your own
middleware above: a dispatch middleware that changes `User` (its identities or claims), `RequestServices`, the
endpoint or the route values refuses the call. One that returns without awaiting `next` keeps the call and its slot
until the endpoint has ended. The dispatch runs in its own execution context, so the MCP request's own ambient
principal is never changed.

Take a host whose `[Permission(AdminPermission.X)]` is an `IAsyncAuthorizationFilter` that checks
`Identity.Current.HasPermission(...)`, where `Identity.Current` reads `Thread.CurrentPrincipal`, which the host's own
middleware sets with `Identity.Set(identity)`: it takes a `ClaimsIdentity`, not a principal. Without a dispatch middleware every tool call would be denied. The
factory above maps the Entra user to admin permissions; the middleware makes that principal ambient:

```csharp
builder.Services.AddSingleton<IHostEndpointDispatchMiddleware, HostIdentityMiddleware>();

internal sealed class HostIdentityMiddleware : IHostEndpointDispatchMiddleware
{
    public async Task InvokeAsync(HttpContext ctx, McpCaller caller, Func<Task> next, CancellationToken cancellationToken)
    {
        // Identity.Set takes a ClaimsIdentity: the identity of the principal IMcpHostPrincipalFactory built.
        Identity.Set((ClaimsIdentity)ctx.User.Identity!);
        await next();
    }
}
```

### Antiforgery

For a call with a body (a write tool, or a read-only tool over POST), Beacon **mints a real antiforgery token pair** for the host principal with the host's own `IAntiforgery` and puts it
on the dispatched request (the cookie token as a cookie, the request token in the configured header, or the form
field when the header is disabled). The host's own validation (`[ValidateAntiForgeryToken]`, a global
`AutoValidateAntiforgeryTokenAttribute`, minimal API form endpoints) therefore runs and passes. For minimal API
endpoints that require validation, Beacon validates the request the way `UseAntiforgery()` does and records the
result. Nothing is exempted and real browser requests are validated exactly as before: the tokens are minted
server-side and never leave the process (CSRF cannot apply to a request that never came from a browser). A host
with a custom anti-CSRF scheme (a bespoke header check, an `IAntiforgeryAdditionalDataProvider` that inspects the
request) must make sure it accepts these requests.

### Responses

- 2xx JSON → the JSON as text plus `structuredContent`. MCP structured content must be an object, so a top-level
  JSON array is wrapped as `{ "items": [...] }` (the text content is the unwrapped JSON).
- 2xx text → text. An empty body → a "no content" line.
- Any other content type → a tool error.
- Non-2xx → a tool error with the status, one sentence on whose refusal or failure it is (400/422 the arguments, with the
  arguments the tool takes; 401 the endpoint's own authentication; 403 the host's authorization; 5xx the host
  application) and a short body excerpt, so an assistant does not take the endpoint's answer for a broken Beacon connection.
- An exception in the endpoint → your `IExceptionHandler`s run, in registration order, as `UseExceptionHandler()` runs
  them for a browser request (the host's request pipeline does not run for a dispatched call). The response the first one writes —
  the 403, 404 or 400 problem your application maps a deliberate refusal to — is the tool error, its body passed to the
  agent as the handler wrote it. A handler that takes the exception without setting a status answers 500. An exception no
  handler takes is a generic tool error (the message is not returned or logged). Set `UseHostExceptionHandlers = false` to
  always answer the generic error.
- Over `MaxResponseBytes` → a tool error that returns nothing and names the arguments the tool takes (and a JSON body's properties), so the caller can page or filter on the next call.

**Describing the result (`DescribeResults`).** Off by default. With `o.DescribeResults = true`, each tool whose endpoint
declares a 2xx response type (`ActionResult<T>`, `[ProducesResponseType<T>(200)]`, `.Produces<T>()`, a typed minimal API
or handler result) is listed with an MCP `outputSchema`: the type's JSON schema, exported with your own JSON options (MVC's
for a controller action, the minimal API ones otherwise), so property names and enums read as your endpoint writes them.
An array is described as `{ "items": [...] }`, matching the wrapping above. An endpoint that declares no type
(`IActionResult`, `IResult`), a string or a scalar gets no schema. Turn it on only when the declared types are what the
endpoints really return: a client may refuse a result that does not match its schema, so a 204, a `null` body or a property
that is null despite a non-nullable declaration would fail on a strict client. The schemas are sent with every tool
listing, so they also cost the agent context; they pay off when agents chain your tools or run them from code.

## Audit and privacy

Every call (success, forbidden, refused, invalid arguments, timeout, error) writes an MCP audit row with the tool
name `api_<name>` (or `search_api`), the project, the duration, the caller kind and hash, and the outcome. A call to a
**write tool** is recorded as `api_<name>:write` (whether it was called by name or through `call_api`, and also when
it was refused) so writes can be filtered in the audit log (`tool=api_book_leave:write`) without a schema change.
Metrics still bucket it under `api_*`. The
arguments are stored only as the project's content-retention settings allow: under the
[retention lock](/mcp/server/) they are reduced to their size. Argument values and response bodies are
never written to logs.

`get_context format=agents_md` lists the project's endpoint tools in the brief (name and first description line):
the ones the caller's tool list offers, as the overview does. Write tools are marked *(writes)*.

## Limits

- Write tools are off unless `AllowWriteTools` is on, run for user callers only, and rely on the client's tool
  approval for confirmation (no Beacon-side approval or elicitation step).
- The host's **request pipeline does not run**: only the middleware you register for dispatch and the endpoint's own
  pipeline. Name what the endpoint needs (a tenant, a culture, an admin user loaded into `HttpContext.Items`) with
  `UseMiddleware<T>()` / `Use(...)` on the tool options, or write an `IHostEndpointDispatchMiddleware`. Registered
  middleware runs after authorization, cannot change the principal, and gets no `OnStarting` / `OnCompleted` callbacks.
  A global MVC `AuthorizeFilter` whose policy names authentication schemes re-authenticates by scheme, finds no
  cookie and denies; express such rules as endpoint metadata (`[Authorize]` / policy attributes) instead.
- Endpoint metadata that names an authentication scheme fails startup unless the scheme is in
  `TrustedAuthenticationSchemes`.
- File uploads and downloads are not supported; collections of objects in form models are not flattened.
- The request host is `localhost` and there is no remote IP address; do not rely on either for authorization.
- Parameter names from custom binders are not known, so their fields are free-form.
