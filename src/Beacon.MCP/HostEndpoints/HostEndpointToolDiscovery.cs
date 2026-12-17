using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Beacon.Core.HostData;
using Beacon.Core.HostEndpoints;

namespace Beacon.MCP.HostEndpoints;

/// <summary>
/// Turns the host's endpoints that carry <see cref="IBeaconToolMetadata"/> into tool descriptors: name and read-only
/// (or opted-in write) checks, the HTTP method, one MCP argument per bound value (from ApiExplorer when it describes the endpoint, else
/// from the action's parameters) and the input JSON schema. Every problem is collected and thrown together, so a
/// misconfigured host fails startup with the whole list.
/// </summary>
internal sealed partial class HostEndpointToolDiscovery(
    IXmlDocumentationProvider documentation,
    IServiceProviderIsService? serviceCheck)
{
    private const int MaxFlattenDepth = 3;

    private static readonly JsonSerializerOptions SchemaOptions = CreateSchemaOptions();

    // Credentials, framing, forwarding (a host's UseForwardedHeaders would take the client address or scheme from them)
    // and method overrides (UseHttpMethodOverride would turn a read-only POST into another verb): never a tool argument
    // or a dispatch header. Every X-Forwarded-* header is refused too (IsForbiddenHeader).
    internal static readonly IReadOnlySet<string> ForbiddenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization",
        "Cookie",
        "Host",
        "Content-Type",
        "Content-Length",
        "Transfer-Encoding",
        "Forwarded",
        "X-HTTP-Method-Override"
    };

    private const string ForwardedHeaderPrefix = "X-Forwarded-";

    private static readonly IReadOnlySet<Type> SpecialTypes = new HashSet<Type>
    {
        typeof(CancellationToken),
        typeof(HttpContext),
        typeof(HttpRequest),
        typeof(HttpResponse),
        typeof(ClaimsPrincipal),
        typeof(Stream),
        typeof(PipeReader)
    };

    [GeneratedRegex("^[a-z][a-z0-9_]{2,47}$", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex NamePattern();

    /// <summary>A header that can be neither a tool argument nor a dispatch header: <see cref="ForbiddenHeaders"/> or any X-Forwarded-* header.</summary>
    internal static bool IsForbiddenHeader(string name) =>
        ForbiddenHeaders.Contains(name) || name.StartsWith(ForwardedHeaderPrefix, StringComparison.OrdinalIgnoreCase);

    /// <param name="authenticationSchemes">
    /// The authentication schemes the endpoint's combined authorization policy names (empty for an anonymous endpoint).
    /// Null when the host has no authorization services; every endpoint then reads as naming none.
    /// </param>
    /// <param name="trustedAuthenticationSchemes"><see cref="HostEndpointToolOptions.TrustedAuthenticationSchemes"/>.</param>
    /// <param name="allowWriteTools"><see cref="HostEndpointToolOptions.AllowWriteTools"/>.</param>
    /// <param name="callerBoundArguments">The argument names <see cref="HostEndpointToolOptions.BindFromCaller(string, string)"/> fills.</param>
    /// <param name="descriptionNote"><see cref="HostEndpointToolOptions.DescriptionNote"/>.</param>
    /// <param name="allowReadOnlyPost"><see cref="HostEndpointToolOptions.AllowReadOnlyPost"/>.</param>
    /// <param name="warnings">Receives one line per endpoint that is not exposed but does not fail startup.</param>
    /// <param name="parameterPolicies">
    /// The host's <see cref="ParameterPolicyFactory"/>, which turns the route's inline constraints into the
    /// <see cref="IRouteConstraint"/>s routing evaluates. Null when the host has no routing services: a route with an
    /// inline constraint then fails startup, since its values could not be checked.
    /// </param>
    public IReadOnlyList<HostEndpointToolDescriptor> Discover(
        IEnumerable<Endpoint> endpoints,
        IReadOnlyList<ApiDescription> apiDescriptions,
        bool hasFallbackPolicy,
        Func<Endpoint, IReadOnlyCollection<string>>? authenticationSchemes = null,
        IReadOnlyCollection<string>? trustedAuthenticationSchemes = null,
        bool allowWriteTools = false,
        IReadOnlyCollection<string>? callerBoundArguments = null,
        Func<HostEndpointToolNote, string?>? descriptionNote = null,
        bool allowReadOnlyPost = false,
        ICollection<string>? warnings = null,
        ParameterPolicyFactory? parameterPolicies = null,
        ResultSchemaOptions? resultSchemas = null)
    {
        var trusted = new HashSet<string>(trustedAuthenticationSchemes ?? [], StringComparer.Ordinal);
        var callerBound = new HashSet<string>(callerBoundArguments ?? [], StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var tools = new List<HostEndpointToolDescriptor>();
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var endpoint in endpoints)
        {
            var metadata = endpoint.Metadata.GetMetadata<IBeaconToolMetadata>();
            if (metadata == null)
            {
                continue;
            }

            var display = endpoint.DisplayName ?? "(unnamed endpoint)";
            var endpointFailures = new List<string>();

            if (!NamePattern().IsMatch(metadata.Name ?? string.Empty))
            {
                endpointFailures.Add($"tool name '{metadata.Name}' must match ^[a-z][a-z0-9_]{{2,47}}$");
            }
            else if (owners.TryGetValue(metadata.Name, out var owner))
            {
                endpointFailures.Add($"tool name '{metadata.Name}' is already used by {owner}");
            }
            else
            {
                owners[metadata.Name] = display;
            }

            if (!metadata.IsReadOnlyDeclared)
            {
                endpointFailures.Add("ReadOnly must be declared explicitly — true for a read-only endpoint, false for a write tool (which also needs HostEndpointToolOptions.AllowWriteTools); Beacon never infers it from the HTTP verb");
            }
            else if (!metadata.ReadOnly && !allowWriteTools)
            {
                endpointFailures.Add("it is declared ReadOnly = false (a write tool) and write tools are off; set HostEndpointToolOptions.AllowWriteTools = true to expose write tools, or declare ReadOnly = true if the endpoint changes nothing");
            }
            else if (metadata.ReadOnly && metadata.Destructive)
            {
                endpointFailures.Add("it is declared both ReadOnly = true and Destructive = true; Destructive applies only to write tools (ReadOnly = false)");
            }

            if (IsMarkedOnTheControllerClass(endpoint))
            {
                endpointFailures.Add("[BeaconTool] is on the controller class, which would make every action of it a tool under one name; put it on the action");
            }

            if (!HasAuthorizationDecision(endpoint) && !hasFallbackPolicy)
            {
                endpointFailures.Add("the endpoint declares no authorization ([Authorize], a policy, or [AllowAnonymous]) and the host has no fallback authorization policy; Beacon refuses to expose it");
            }

            var untrustedSchemes = (authenticationSchemes?.Invoke(endpoint) ?? [])
                .Where(x => !trusted.Contains(x))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (untrustedSchemes.Count > 0)
            {
                endpointFailures.Add(
                    $"its authorization policy requires authentication scheme(s) {string.Join(", ", untrustedSchemes.Select(x => $"'{x}'"))}, which Beacon's in-process dispatch cannot satisfy (it authorizes the MCP caller's principal and never runs that scheme); list the scheme in HostEndpointToolOptions.TrustedAuthenticationSchemes only if the MCP caller is an acceptable stand-in for it");
            }

            if (endpoint is not RouteEndpoint routeEndpoint)
            {
                endpointFailures.Add("only route endpoints can be exposed");
            }
            else if (endpointFailures.Count == 0)
            {
                var verbWarning = metadata.ReadOnly ? ReadOnlyVerbWarning(routeEndpoint, allowReadOnlyPost) : null;
                if (verbWarning != null)
                {
                    warnings?.Add($"{display} [{metadata.Name}]: {verbWarning}");
                }

                if (verbWarning == null || allowReadOnlyPost)
                {
                    try
                    {
                        tools.Add(Describe(routeEndpoint, metadata, apiDescriptions, callerBound, descriptionNote, parameterPolicies, resultSchemas));
                    }
                    catch (HostEndpointToolDefinitionException ex)
                    {
                        endpointFailures.Add(ex.Message);
                    }
                }
            }

            failures.AddRange(endpointFailures.Select(x => $"{display} [{metadata.Name}]: {x}"));
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                "Beacon host endpoint tools are misconfigured:\n- " + string.Join("\n- ", failures));
        }

        return tools
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();
    }

    // A class-level marker is for handler classes whose framework copies class attributes into the endpoint's metadata
    // (one class, one endpoint); on an MVC controller it would land on every action.
    private static bool IsMarkedOnTheControllerClass(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
        && action.MethodInfo.GetCustomAttribute<BeaconToolAttribute>() == null
        && action.ControllerTypeInfo.GetCustomAttribute<BeaconToolAttribute>() != null;

    internal static bool HasAuthorizationDecision(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null
        || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0
        || endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>().Count > 0
        || endpoint.Metadata.GetOrderedMetadata<IAuthorizationRequirementData>().Count > 0;

    private HostEndpointToolDescriptor Describe(
        RouteEndpoint endpoint,
        IBeaconToolMetadata metadata,
        IReadOnlyList<ApiDescription> apiDescriptions,
        IReadOnlySet<string> callerBound,
        Func<HostEndpointToolNote, string?>? descriptionNote,
        ParameterPolicyFactory? parameterPolicies,
        ResultSchemaOptions? resultSchemas)
    {
        var httpMethod = ChooseHttpMethod(endpoint);
        var method = ResolveMethod(endpoint);
        var methodDocs = method == null ? null : documentation.GetMethodDocumentation(method);

        var apiDescription = FindApiDescription(endpoint, metadata, apiDescriptions, httpMethod);
        var parameters = apiDescription != null
            ? FromApiDescription(endpoint, apiDescription, httpMethod, methodDocs)
            : FromSignature(endpoint, httpMethod, methodDocs);

        var duplicate = parameters
            .GroupBy(x => x.ArgumentName, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Count() > 1)
            .FirstOrDefault();
        if (duplicate != null)
        {
            throw new HostEndpointToolDefinitionException($"two bound values share the argument name '{duplicate.Key}'");
        }

        if (parameters.Any(x => x.Source == HostEndpointParameterSource.Body)
            && parameters.Any(x => x.Source == HostEndpointParameterSource.Form))
        {
            throw new HostEndpointToolDefinitionException("an endpoint cannot bind both a JSON body and form fields");
        }

        if (parameters.Any(x => x.Source is HostEndpointParameterSource.Body or HostEndpointParameterSource.Form)
            && !HostEndpointToolDescriptor.HasBody(httpMethod))
        {
            throw new HostEndpointToolDefinitionException($"{httpMethod} cannot carry the body or form values the endpoint binds");
        }

        var (asked, callerBindings) = BindFromCaller(parameters, callerBound);

        var route = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
        var summary = FirstNonEmpty(
            metadata.Description,
            methodDocs?.Summary,
            endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary,
            endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description)
            ?? $"Calls {httpMethod} {route} on the host application.";

        var tool = new HostEndpointToolNote(metadata.Name, httpMethod, route, metadata.ReadOnly);
        var note = descriptionNote == null ? tool.DefaultNote : NoteOf(descriptionNote, tool);
        var description = string.IsNullOrWhiteSpace(note)
            ? summary.Trim()
            : $"{summary.Trim()}\n\n{note.Trim()}";

        return new HostEndpointToolDescriptor(
            metadata.Name,
            HostEndpointToolDescriptor.ToolNamePrefix + metadata.Name,
            description,
            httpMethod,
            endpoint,
            asked,
            BuildInputSchema(asked),
            metadata.ReadOnly,
            !metadata.ReadOnly && metadata.Destructive,
            !metadata.ReadOnly && metadata.Idempotent)
        {
            Title = metadata.Title,
            OutputSchema = resultSchemas == null ? null : OutputSchemaOf(endpoint, apiDescription, resultSchemas),
            CallerBindings = callerBindings,
            CallerBoundNames = callerBound,
            RouteConstraints = RouteConstraintsOf(endpoint.RoutePattern, parameterPolicies)
        };
    }

    /// <summary>
    /// A warning for a read-only tool whose HTTP method is not GET or HEAD, or null. With
    /// <see cref="HostEndpointToolOptions.AllowReadOnlyPost"/> on (the default) the tool is still exposed, as before;
    /// with it off, only GET and HEAD read-only tools are.
    /// </summary>
    private static string? ReadOnlyVerbWarning(Endpoint endpoint, bool allowReadOnlyPost)
    {
        var method = ChooseHttpMethod(endpoint);
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            return null;
        }

        if (!allowReadOnlyPost)
        {
            return $"it is declared ReadOnly = true but accepts only {method}, and HostEndpointToolOptions.AllowReadOnlyPost is off, so it is not exposed; expose it with GET, or declare it a write tool (ReadOnly = false, with AllowWriteTools)";
        }

        return HttpMethods.IsPost(method)
            ? "it is declared ReadOnly = true but accepts only POST; it is exposed as a read (a grid or a search over POST). Set HostEndpointToolOptions.AllowReadOnlyPost = false to expose read-only tools on GET and HEAD only"
            : $"it is declared ReadOnly = true but accepts only {method}, a verb that normally changes data; it is exposed as a read because the host declared it so. Declare it a write tool (ReadOnly = false, with AllowWriteTools) if it changes anything, or set HostEndpointToolOptions.AllowReadOnlyPost = false to expose read-only tools on GET and HEAD only";
    }

    /// <summary>
    /// The constraints routing would evaluate on the route's values (<c>{id:int}</c>, <c>{slug:regex(...)}</c>, a custom
    /// <see cref="IRouteConstraint"/>), resolved as the host's matcher resolves them. Other parameter policies
    /// (transformers) do not judge an incoming value and are left out.
    /// </summary>
    private static List<HostEndpointRouteConstraint> RouteConstraintsOf(RoutePattern pattern, ParameterPolicyFactory? parameterPolicies)
    {
        var constraints = new List<HostEndpointRouteConstraint>();
        foreach (var (name, references) in pattern.ParameterPolicies)
        {
            var parameter = pattern.GetParameter(name);
            foreach (var reference in references)
            {
                var policy = parameterPolicies != null && parameter != null
                    ? CreatePolicy(parameterPolicies, parameter, reference)
                    : reference.ParameterPolicy
                        ?? throw new HostEndpointToolDefinitionException($"route parameter '{name}' has the constraint '{reference.Content}', which cannot be checked without the host's routing services");

                if (policy is IRouteConstraint constraint)
                {
                    constraints.Add(new HostEndpointRouteConstraint(name, constraint));
                }
            }
        }

        return constraints;
    }

    private static IParameterPolicy CreatePolicy(
        ParameterPolicyFactory parameterPolicies,
        RoutePatternParameterPart parameter,
        RoutePatternParameterPolicyReference reference)
    {
        try
        {
            return parameterPolicies.Create(parameter, reference);
        }
        catch (InvalidOperationException ex)
        {
            throw new HostEndpointToolDefinitionException($"route parameter '{parameter.Name}' has a constraint the host's routing cannot resolve: {ex.Message}");
        }
    }

    // The host's function runs once per tool at startup; a throw is reported like any other definition error, naming the
    // endpoint, instead of failing startup with the host's bare exception.
    private static string? NoteOf(Func<HostEndpointToolNote, string?> descriptionNote, HostEndpointToolNote tool)
    {
        try
        {
            return descriptionNote(tool);
        }
        catch (Exception ex)
        {
            throw new HostEndpointToolDefinitionException($"HostEndpointToolOptions.DescriptionNote threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Takes the caller-bound arguments out of what the agent is asked for: a scalar route, query, header or form value
    /// leaves the parameters, and a top-level property of the JSON body leaves the body's schema and its required list
    /// (a body left with no required property becomes optional). A bound name matching a value of another shape fails
    /// startup.
    /// </summary>
    private static (List<HostEndpointToolParameter> Asked, List<HostEndpointCallerBinding> Bindings) BindFromCaller(
        IReadOnlyList<HostEndpointToolParameter> parameters,
        IReadOnlySet<string> callerBound)
    {
        var asked = new List<HostEndpointToolParameter>();
        var bindings = new List<HostEndpointCallerBinding>();

        foreach (var parameter in parameters)
        {
            if (parameter.Source == HostEndpointParameterSource.Body)
            {
                asked.Add(WithoutCallerBoundProperties(parameter, callerBound, bindings));
                continue;
            }

            if (!callerBound.Contains(parameter.ArgumentName))
            {
                asked.Add(parameter);
                continue;
            }

            if (parameter.Shape != HostEndpointParameterShape.Scalar)
            {
                throw new HostEndpointToolDefinitionException($"'{parameter.ArgumentName}' is bound from the caller but takes several values; only a single value can be");
            }

            bindings.Add(new HostEndpointCallerBinding(parameter.ArgumentName, parameter));
        }

        return (asked, bindings);
    }

    private static HostEndpointToolParameter WithoutCallerBoundProperties(
        HostEndpointToolParameter body,
        IReadOnlySet<string> callerBound,
        List<HostEndpointCallerBinding> bindings)
    {
        if (callerBound.Count == 0
            || JsonNode.Parse(body.Schema.GetRawText()) is not JsonObject schema
            || schema["properties"] is not JsonObject properties)
        {
            return body;
        }

        var names = properties
            .Select(x => x.Key)
            .Where(callerBound.Contains)
            .ToList();
        if (names.Count == 0)
        {
            return body;
        }

        var required = schema["required"] as JsonArray;
        foreach (var name in names)
        {
            bindings.Add(new HostEndpointCallerBinding(name, null, name, SchemaType(properties[name])));
            properties.Remove(name);

            var entry = required?
                .Where(x => x is JsonValue value && value.TryGetValue<string>(out var text) && text == name)
                .FirstOrDefault();
            if (entry != null)
            {
                required!.Remove(entry);
            }
        }

        return body with
        {
            Schema = JsonSerializer.SerializeToElement(schema),
            Required = body.Required && required is { Count: > 0 }
        };
    }

    // The first JSON schema type that is not "null" ("integer", "number", "boolean", "string"), or null.
    private static string? SchemaType(JsonNode? schema)
    {
        var type = schema?["type"];

        return type switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            JsonArray types => types
                .Select(x => x is JsonValue item && item.TryGetValue<string>(out var text) ? text : null)
                .Where(x => x is not null and not "null")
                .FirstOrDefault(),
            _ => null
        };
    }

    private static string ChooseHttpMethod(Endpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
        if (methods.Count == 0)
        {
            return HttpMethods.Get;
        }

        return methods
            .Where(HttpMethods.IsGet)
            .FirstOrDefault() ?? methods[0].ToUpperInvariant();
    }

    private static MethodInfo? ResolveMethod(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.MethodInfo
        ?? endpoint.Metadata.GetMetadata<MethodInfo>();

    private static ApiDescription? FindApiDescription(
        Endpoint endpoint,
        IBeaconToolMetadata metadata,
        IReadOnlyList<ApiDescription> apiDescriptions,
        string httpMethod)
    {
        var action = endpoint.Metadata.GetMetadata<ActionDescriptor>();

        var matches = apiDescriptions
            .Where(x => action != null
                ? ReferenceEquals(x.ActionDescriptor, action)
                : x.ActionDescriptor.EndpointMetadata.Any(y => ReferenceEquals(y, metadata)))
            .ToList();

        return matches
            .Where(x => string.Equals(x.HttpMethod, httpMethod, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault() ?? matches.FirstOrDefault();
    }

    private List<HostEndpointToolParameter> FromApiDescription(
        RouteEndpoint endpoint,
        ApiDescription apiDescription,
        string httpMethod,
        XmlMethodDocumentation? methodDocs)
    {
        var parameters = new List<HostEndpointToolParameter>();
        var routeParameters = RouteParameterNames(endpoint);

        foreach (var description in apiDescription.ParameterDescriptions)
        {
            var type = description.Type ?? description.ModelMetadata?.ModelType ?? typeof(string);
            var source = description.Source;

            if (source == BindingSource.Services || source == BindingSource.Special || SpecialTypes.Contains(type))
            {
                continue;
            }

            if (source == BindingSource.FormFile || IsFileType(type))
            {
                throw new HostEndpointToolDefinitionException($"parameter '{description.Name}' binds a file upload, which tools cannot send");
            }

            var parameterName = description.ParameterDescriptor?.Name;
            var isTopLevel = parameterName != null && string.Equals(parameterName, description.Name, StringComparison.OrdinalIgnoreCase);
            // The value's own [Description] comes before the XML docs, as it does for a flattened model and a JSON body:
            // an endpoint's metadata (a minimal API's, a Warp handler's [AsParameters] record) carries no description of
            // its own, and the attribute is then the only place a host without an XML file can say what the value means.
            var attributes = AttributesOf(endpoint, description, isTopLevel);
            var text = FirstNonEmpty(
                description.ModelMetadata?.Description,
                DescriptionOf(attributes),
                isTopLevel ? DescribeParameterFromDocs(methodDocs, parameterName!) : null,
                description.ModelMetadata is { MetadataKind: ModelMetadataKind.Property, ContainerType: { } container, PropertyName: { } property }
                    ? documentation.GetPropertySummary(container, property)
                    : null);

            var required = description.IsRequired || (routeParameters.TryGetValue(description.Name, out var optional) && !optional);

            if (source == BindingSource.Body)
            {
                parameters.Add(Parameter(description.Name, description.Name, HostEndpointParameterSource.Body, HostEndpointParameterShape.Json, required, text, type));
                continue;
            }

            if (source == BindingSource.Custom || (description.BindingInfo?.BinderType != null && !IsSimpleOrCollection(type)))
            {
                parameters.Add(RawFields(description.Name, HostEndpointToolDescriptor.HasBody(httpMethod) ? HostEndpointParameterSource.Form : HostEndpointParameterSource.Query, required, text));
                continue;
            }

            var target = source == BindingSource.Path ? HostEndpointParameterSource.Route
                : source == BindingSource.Query ? HostEndpointParameterSource.Query
                : source == BindingSource.Header ? HostEndpointParameterSource.Header
                : source == BindingSource.Form ? HostEndpointParameterSource.Form
                : routeParameters.ContainsKey(description.Name) ? HostEndpointParameterSource.Route
                : HostEndpointToolDescriptor.HasBody(httpMethod) ? HostEndpointParameterSource.Form
                : HostEndpointParameterSource.Query;

            if (!IsSimpleOrCollection(type))
            {
                parameters.AddRange(Flatten(type, string.Empty, target, 0));
                continue;
            }

            parameters.Add(Simple(description.Name, description.Name, target, type, required, text, attributes));
        }

        return parameters;
    }

    // Where a value's own attributes are declared: the action's parameter, or the property of the model it is bound into.
    private static ICustomAttributeProvider? AttributesOf(Endpoint endpoint, ApiParameterDescription description, bool isTopLevel)
    {
        if (description.ModelMetadata is { MetadataKind: ModelMetadataKind.Property, ContainerType: { } container, PropertyName: { } property })
        {
            return container.GetProperty(property, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        }

        if (!isTopLevel)
        {
            return null;
        }

        // A controller action's descriptor carries the parameter; a minimal API's does not, so it is found on the delegate.
        return (description.ParameterDescriptor as ControllerParameterDescriptor)?.ParameterInfo
            ?? ResolveMethod(endpoint)?
                .GetParameters()
                .Where(x => string.Equals(x.Name, description.ParameterDescriptor?.Name, StringComparison.Ordinal))
                .FirstOrDefault();
    }

    private List<HostEndpointToolParameter> FromSignature(RouteEndpoint endpoint, string httpMethod, XmlMethodDocumentation? methodDocs)
    {
        var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (action != null)
        {
            return FromControllerAction(endpoint, action, httpMethod, methodDocs);
        }

        var method = endpoint.Metadata.GetMetadata<MethodInfo>();
        if (method == null)
        {
            return [];
        }

        return FromDelegate(endpoint, method, httpMethod, methodDocs);
    }

    private List<HostEndpointToolParameter> FromControllerAction(
        RouteEndpoint endpoint,
        ControllerActionDescriptor action,
        string httpMethod,
        XmlMethodDocumentation? methodDocs)
    {
        var parameters = new List<HostEndpointToolParameter>();
        var routeParameters = RouteParameterNames(endpoint);

        foreach (var descriptor in action.Parameters)
        {
            var type = descriptor.ParameterType;
            var bindingInfo = descriptor.BindingInfo;
            var source = bindingInfo?.BindingSource;
            var parameterInfo = (descriptor as ControllerParameterDescriptor)?.ParameterInfo;

            if (source == BindingSource.Services || source == BindingSource.Special || SpecialTypes.Contains(type))
            {
                continue;
            }

            if (source == BindingSource.FormFile || IsFileType(type))
            {
                throw new HostEndpointToolDefinitionException($"parameter '{descriptor.Name}' binds a file upload, which tools cannot send");
            }

            var httpName = bindingInfo?.BinderModelName ?? descriptor.Name;
            var text = FirstNonEmpty(DescribeParameterFromDocs(methodDocs, descriptor.Name), DescriptionOf(parameterInfo));
            var required = HasRequiredAttribute(parameterInfo) || (routeParameters.TryGetValue(httpName, out var optional) && !optional);

            if (source == BindingSource.Body)
            {
                parameters.Add(Parameter(descriptor.Name, descriptor.Name, HostEndpointParameterSource.Body, HostEndpointParameterShape.Json, required, text, type));
                continue;
            }

            if (source == BindingSource.Header)
            {
                parameters.Add(Simple(descriptor.Name, httpName, HostEndpointParameterSource.Header, type, required, text, parameterInfo));
                continue;
            }

            var carrier = HostEndpointToolDescriptor.HasBody(httpMethod) ? HostEndpointParameterSource.Form : HostEndpointParameterSource.Query;

            if (bindingInfo?.BinderType != null || source == BindingSource.Custom)
            {
                if (IsSimpleOrCollection(type))
                {
                    parameters.Add(Simple(descriptor.Name, httpName, carrier, type, required, text, parameterInfo));
                }
                else
                {
                    parameters.Add(RawFields(descriptor.Name, carrier, required, text));
                }

                continue;
            }

            var target = source == BindingSource.Path ? HostEndpointParameterSource.Route
                : source == BindingSource.Query ? HostEndpointParameterSource.Query
                : source == BindingSource.Form ? HostEndpointParameterSource.Form
                : routeParameters.ContainsKey(httpName) ? HostEndpointParameterSource.Route
                : carrier;

            if (!IsSimpleOrCollection(type))
            {
                // MVC binds a top-level model from unprefixed keys unless the binding names a prefix explicitly.
                var prefix = bindingInfo?.BinderModelName is { Length: > 0 } explicitName ? explicitName + "." : string.Empty;
                parameters.AddRange(Flatten(type, prefix, target, 0));
                continue;
            }

            parameters.Add(Simple(descriptor.Name, httpName, target, type, required, text, parameterInfo));
        }

        return parameters;
    }

    private List<HostEndpointToolParameter> FromDelegate(
        RouteEndpoint endpoint,
        MethodInfo method,
        string httpMethod,
        XmlMethodDocumentation? methodDocs)
    {
        var parameters = new List<HostEndpointToolParameter>();
        var routeParameters = RouteParameterNames(endpoint);
        var nullability = new NullabilityInfoContext();

        foreach (var parameterInfo in method.GetParameters())
        {
            var type = parameterInfo.ParameterType;
            var attributes = parameterInfo.GetCustomAttributes(true);
            var name = parameterInfo.Name ?? string.Empty;

            if (attributes.OfType<AsParametersAttribute>().Any())
            {
                throw new HostEndpointToolDefinitionException($"parameter '{name}' uses [AsParameters], which tools do not support; bind its members individually");
            }

            if (SpecialTypes.Contains(type)
                || attributes.OfType<IFromServiceMetadata>().Any()
                || attributes.OfType<FromKeyedServicesAttribute>().Any()
                || (serviceCheck?.IsService(type) ?? false))
            {
                continue;
            }

            if (IsFileType(type))
            {
                throw new HostEndpointToolDefinitionException($"parameter '{name}' binds a file upload, which tools cannot send");
            }

            var text = FirstNonEmpty(DescribeParameterFromDocs(methodDocs, name), DescriptionOf(parameterInfo));
            var required = HasRequiredAttribute(parameterInfo) || IsRequiredByDelegateRules(parameterInfo, nullability);

            if (attributes.OfType<IFromBodyMetadata>().Any())
            {
                parameters.Add(Parameter(name, name, HostEndpointParameterSource.Body, HostEndpointParameterShape.Json, required, text, type));
                continue;
            }

            if (attributes.OfType<IFromHeaderMetadata>().FirstOrDefault() is { } header)
            {
                parameters.Add(Simple(name, header.Name ?? name, HostEndpointParameterSource.Header, type, required, text, parameterInfo));
                continue;
            }

            if (attributes.OfType<IFromRouteMetadata>().FirstOrDefault() is { } route)
            {
                parameters.Add(Simple(name, route.Name ?? name, HostEndpointParameterSource.Route, type, true, text, parameterInfo));
                continue;
            }

            if (attributes.OfType<IFromQueryMetadata>().FirstOrDefault() is { } query)
            {
                parameters.Add(Simple(name, query.Name ?? name, HostEndpointParameterSource.Query, type, required, text, parameterInfo));
                continue;
            }

            if (attributes.OfType<IFromFormMetadata>().FirstOrDefault() is { } form)
            {
                if (IsSimpleOrCollection(type))
                {
                    parameters.Add(Simple(name, form.Name ?? name, HostEndpointParameterSource.Form, type, required, text, parameterInfo));
                }
                else
                {
                    var prefix = form.Name is { Length: > 0 } explicitName ? explicitName + "." : string.Empty;
                    parameters.AddRange(Flatten(type, prefix, HostEndpointParameterSource.Form, 0));
                }

                continue;
            }

            if (routeParameters.TryGetValue(name, out var optional))
            {
                parameters.Add(Simple(name, name, HostEndpointParameterSource.Route, type, !optional, text, parameterInfo));
                continue;
            }

            if (IsSimpleOrCollection(type))
            {
                parameters.Add(Simple(name, name, HostEndpointParameterSource.Query, type, required, text, parameterInfo));
                continue;
            }

            if (!HostEndpointToolDescriptor.HasBody(httpMethod))
            {
                throw new HostEndpointToolDefinitionException($"parameter '{name}' is a complex type inferred as a JSON body, which {httpMethod} cannot carry");
            }

            parameters.Add(Parameter(name, name, HostEndpointParameterSource.Body, HostEndpointParameterShape.Json, required, text, type));
        }

        return parameters;
    }

    private IEnumerable<HostEndpointToolParameter> Flatten(Type type, string prefix, HostEndpointParameterSource source, int depth)
    {
        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.CanWrite)
            .Where(x => x.GetIndexParameters().Length == 0)
            .Where(x => x.GetCustomAttribute<BindNeverAttribute>() == null)
            .OrderBy(x => x.MetadataToken);

        foreach (var property in properties)
        {
            var key = prefix + (property.GetCustomAttributes(true).OfType<IModelNameProvider>().FirstOrDefault()?.Name ?? property.Name);
            var text = FirstNonEmpty(DescriptionOf(property), documentation.GetPropertySummary(property.DeclaringType!, property.Name));
            var required = property.GetCustomAttribute<RequiredAttribute>() != null || property.GetCustomAttribute<BindRequiredAttribute>() != null;

            if (IsSimpleOrCollection(property.PropertyType))
            {
                yield return Simple(key, key, source, property.PropertyType, required, text, property);
                continue;
            }

            if (depth + 1 >= MaxFlattenDepth || CollectionElement(property.PropertyType) != null || IsFileType(property.PropertyType))
            {
                // Collections of objects (Items[0].Name) and deep graphs are not flattened; tools leave them unset.
                continue;
            }

            foreach (var nested in Flatten(property.PropertyType, key + ".", source, depth + 1))
            {
                yield return nested;
            }
        }
    }

    private static HostEndpointToolParameter Simple(
        string argumentName,
        string httpName,
        HostEndpointParameterSource source,
        Type type,
        bool required,
        string? description,
        ICustomAttributeProvider? attributes = null)
    {
        if (source == HostEndpointParameterSource.Header && IsForbiddenHeader(httpName))
        {
            throw new HostEndpointToolDefinitionException($"header '{httpName}' cannot be a tool argument");
        }

        var shape = CollectionElement(type) != null ? HostEndpointParameterShape.Collection : HostEndpointParameterShape.Scalar;

        return Parameter(argumentName, httpName, source, shape, required, description, type, attributes);
    }

    private static HostEndpointToolParameter RawFields(string name, HostEndpointParameterSource source, bool required, string? description)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = new JsonObject
            {
                ["type"] = new JsonArray("string", "number", "boolean")
            },
            ["description"] = FirstNonEmpty(description, "Bound by a custom model binder") + ". Each member is sent as its own " +
                (source == HostEndpointParameterSource.Form ? "form field" : "query value") + " (for example page, pageSize, sort, filter)."
        };

        return new HostEndpointToolParameter(name, name, source, HostEndpointParameterShape.RawFields, required, description, JsonSerializer.SerializeToElement(schema));
    }

    private static HostEndpointToolParameter Parameter(
        string argumentName,
        string httpName,
        HostEndpointParameterSource source,
        HostEndpointParameterShape shape,
        bool required,
        string? description,
        Type type,
        ICustomAttributeProvider? attributes = null)
    {
        var schema = SchemaFor(type);
        if (!string.IsNullOrWhiteSpace(description) && schema is JsonObject schemaObject)
        {
            schemaObject["description"] = description;
        }

        ApplyAllowedValues(schema, attributes);

        return new HostEndpointToolParameter(argumentName, httpName, source, shape, required, description, JsonSerializer.SerializeToElement(schema));
    }

    internal static JsonNode SchemaFor(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsEnum)
        {
            // Model binding accepts enum names; the exporter would describe the numeric JSON form.
            return new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(Enum.GetNames(underlying).Select(x => (JsonNode?)x).ToArray())
            };
        }

        try
        {
            return JsonSchemaExporter.GetJsonSchemaAsNode(SchemaOptions, type, new JsonSchemaExporterOptions
            {
                TreatNullObliviousAsNonNullable = true,
                TransformSchemaNode = DescribeSchemaNode
            });
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return new JsonObject();
        }
    }

    private static JsonNode DescribeSchemaNode(JsonSchemaExporterContext context, JsonNode schema)
    {
        var provider = context.PropertyInfo?.AttributeProvider;
        var description = provider?.GetCustomAttributes(typeof(DescriptionAttribute), true).OfType<DescriptionAttribute>().FirstOrDefault()?.Description;
        if (!string.IsNullOrWhiteSpace(description) && schema is JsonObject schemaObject)
        {
            schemaObject.Insert(0, "description", description);
        }

        ApplyAllowedValues(schema, provider);

        return schema;
    }

    /// <summary>
    /// A value the host limits with <c>[AllowedValues]</c> is described as a JSON schema <c>enum</c>, so an agent picks one
    /// of them instead of guessing a string. The endpoint's type and binding are unchanged; whether the host also
    /// validates the attribute is the host's concern. A collection is left alone: the attribute is about the whole value,
    /// not its elements.
    /// </summary>
    private static void ApplyAllowedValues(JsonNode schema, ICustomAttributeProvider? provider)
    {
        var values = provider?
            .GetCustomAttributes(typeof(AllowedValuesAttribute), true)
            .OfType<AllowedValuesAttribute>()
            .FirstOrDefault()?
            .Values;
        if (values is not { Length: > 0 }
            || schema is not JsonObject target
            || target.ContainsKey("enum")
            || target.ContainsKey("items"))
        {
            return;
        }

        target["enum"] = new JsonArray(values.Select(x => JsonSerializer.SerializeToNode(x, x?.GetType() ?? typeof(object))).ToArray());
    }

    /// <summary>
    /// The schema of a successful call's structured content, from the endpoint's declared 2xx response type. An object is
    /// described as it is; an array as <c>{ "items": [...] }</c>, which is how <c>HostEndpointToolService.MapResult</c>
    /// wraps one. Null when the endpoint declares no type, the type cannot be exported, or it is a scalar (a scalar has no
    /// structured content).
    /// </summary>
    internal static JsonElement? OutputSchemaOf(RouteEndpoint endpoint, ApiDescription? apiDescription, ResultSchemaOptions options)
    {
        var type = apiDescription?.SupportedResponseTypes
            .Where(x => x.StatusCode is >= 200 and <= 299)
            .Select(x => x.Type)
            .Where(IsDescribable)
            .FirstOrDefault()
            ?? endpoint.Metadata
                .GetOrderedMetadata<IProducesResponseTypeMetadata>()
                .Where(x => x.StatusCode is >= 200 and <= 299)
                .Select(x => x.Type)
                .Where(IsDescribable)
                .FirstOrDefault();
        if (type == null)
        {
            return null;
        }

        var serializer = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() != null ? options.Controllers : options.Endpoints;

        JsonNode exported;
        try
        {
            exported = JsonSchemaExporter.GetJsonSchemaAsNode(serializer, type, new JsonSchemaExporterOptions
            {
                TreatNullObliviousAsNonNullable = true,
                TransformSchemaNode = DescribeSchemaNode
            });
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        if (exported is not JsonObject schema)
        {
            return null;
        }

        switch (SchemaType(schema))
        {
            case "object":
                // MCP wants the root to be an object; a nullable declaration exports ["object", "null"].
                schema["type"] = "object";

                return JsonSerializer.SerializeToElement(schema);
            case "array":
                var wrapped = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["items"] = schema },
                    ["required"] = new JsonArray("items")
                };

                return JsonSerializer.SerializeToElement(wrapped);
            default:
                return null;
        }
    }

    private static bool IsDescribable(Type? type) =>
        type != null
        && type != typeof(void)
        && type != typeof(object)
        && type != typeof(string)
        && !typeof(IResult).IsAssignableFrom(type)
        && !typeof(Microsoft.AspNetCore.Mvc.IActionResult).IsAssignableFrom(type)
        && !typeof(Stream).IsAssignableFrom(type);

    private static JsonElement BuildInputSchema(IReadOnlyList<HostEndpointToolParameter> parameters)
    {
        var properties = new JsonObject();
        foreach (var parameter in parameters)
        {
            properties[parameter.ArgumentName] = JsonNode.Parse(parameter.Schema.GetRawText());
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        };

        var required = parameters
            .Where(x => x.Required)
            .Select(x => (JsonNode?)x.ArgumentName)
            .ToArray();
        if (required.Length > 0)
        {
            schema["required"] = new JsonArray(required);
        }

        return JsonSerializer.SerializeToElement(schema);
    }

    private static Dictionary<string, bool> RouteParameterNames(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.Parameters
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().IsOptional || x.First().Default != null, StringComparer.OrdinalIgnoreCase);

    internal static bool IsSimpleOrCollection(Type type) =>
        IsSimple(type) || (CollectionElement(type) is { } element && IsSimple(element));

    internal static bool IsSimple(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        return underlying.IsPrimitive
            || underlying.IsEnum
            || underlying == typeof(string)
            || underlying == typeof(decimal)
            || underlying == typeof(DateTime)
            || underlying == typeof(DateTimeOffset)
            || underlying == typeof(DateOnly)
            || underlying == typeof(TimeOnly)
            || underlying == typeof(TimeSpan)
            || underlying == typeof(Guid)
            || underlying == typeof(Uri)
            || TypeDescriptor.GetConverter(underlying).CanConvertFrom(typeof(string));
    }

    internal static Type? CollectionElement(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return type
            .GetInterfaces()
            .Append(type)
            .Where(x => x.IsGenericType)
            .Where(x => x.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(x => x.GetGenericArguments()[0])
            .FirstOrDefault();
    }

    private static bool IsFileType(Type type) =>
        typeof(IFormFile).IsAssignableFrom(type)
        || typeof(IFormFileCollection).IsAssignableFrom(type)
        || (CollectionElement(type) is { } element && typeof(IFormFile).IsAssignableFrom(element));

    private static bool HasRequiredAttribute(ICustomAttributeProvider? provider) =>
        provider != null
        && provider.GetCustomAttributes(true).Any(x => x is RequiredAttribute or BindRequiredAttribute);

    private static bool IsRequiredByDelegateRules(ParameterInfo parameter, NullabilityInfoContext nullability)
    {
        // Minimal APIs reject a missing value for a non-nullable parameter without a default.
        if (parameter.HasDefaultValue)
        {
            return false;
        }

        if (parameter.ParameterType.IsValueType)
        {
            return Nullable.GetUnderlyingType(parameter.ParameterType) == null;
        }

        return nullability.Create(parameter).WriteState == NullabilityState.NotNull;
    }

    private static string? DescribeParameterFromDocs(XmlMethodDocumentation? methodDocs, string parameterName) =>
        methodDocs != null && methodDocs.Parameters.TryGetValue(parameterName, out var text) ? text : null;

    private static string? DescriptionOf(ICustomAttributeProvider? provider) =>
        provider?.GetCustomAttributes(typeof(DescriptionAttribute), true).OfType<DescriptionAttribute>().FirstOrDefault()?.Description;

    private static string? FirstNonEmpty(params string?[] values) =>
        values
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .FirstOrDefault();

    private static JsonSerializerOptions CreateSchemaOptions()
    {
        // Web naming (camelCase), but strict numbers: the lenient read-from-string handling would describe every
        // number as "string or integer" with a regex pattern, which only confuses agents.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.Strict,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.MakeReadOnly();

        return options;
    }
}

internal sealed class HostEndpointToolDefinitionException(string message) : Exception(message);
