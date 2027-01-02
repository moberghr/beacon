---
paths:
  - "src/Beacon.Core/Http/**"
  - "src/Beacon.Connector.{Api,Databricks}/**"
  - "src/Beacon.AI/Services/LlmProviders/**"
  - "src/Beacon.AI.Bedrock/**"
  - "src/Beacon.Core/Notifications/OutboundAddressPolicy.cs"
  - "src/Beacon.Core/Configuration/{LlmEndpointOptions,DataSourceOutboundOptions}.cs"
  - "src/Beacon.Tests/Unit/{ApiConnector,Http,LlmProviders}/**"
---

# Outbound HTTP: API connector, Databricks, LLM providers

> §1.1 and §1.11 in detail for everything that sends an HTTP request to a data source or an LLM provider.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.1 API connector and address guard

- **API connector:** requests go through its named client `ApiConnectorHttpClient.Name` (no redirects, no cookies, no request logging, marked for tracing filters via `ApiConnectorRequests.IsApiConnectorRequest`), which, like the Databricks client (`BeaconHttpClients.Databricks`), connects only to an address `DataSourceOutboundAddresses` allows: its connect callback (`OutboundAddressGuard`) resolves the host and judges every address it would connect to —
  - loopback refused unless `Beacon:DataSources:Outbound:AllowLoopback` (default off) or `Beacon:DataSources:Transport:AllowInsecure`,
  - private networks as `Beacon:DataSources:Outbound:AllowPrivateNetworks` (default on),
  - link-local and cloud metadata, unspecified, multicast and reserved always, also in IPv6 forms (NAT64 under the well-known prefix and those in `Beacon:Notifications:Nat64Prefixes`, `OutboundAddressPolicy.ConfiguredNat64Prefixes`, as the LLM clients' guard too) —
  - with HTTP/3 kept off and, through the system proxy, the destination checked before sending;
  - a refusal is a `DataSourceTransportException` naming the rule, never the address or URL;
  - `ApiHttpClientHelper` refuses routing/method-override/framing/credential headers, control characters in headers and dot segments (also encoded) in paths, and pins scheme, host, port and base path;
  - the data source's credentials are scrubbed (`ApiSecretScrubber`) from responses before tabularising, go to the spec URL on test-connection only when it shares the base URL's origin,
  - and a new config with `ApiKeyLocation.Query` is refused through `IDataSourceProvider.EnsureNewConnectionDataAllowed` (a stored one: one Warning per source per process).
- Never log the spec URL or a query's path.

## §1.1 LLM endpoint

- **LLM endpoint:** a configured endpoint (Azure OpenAI) must use https, http only for a loopback host or under `Beacon:LLM:AllowInsecureEndpoint` (`LlmEndpointRule`, only for the provider that sends to it, `UsesEndpoint`:
  - on save when it is new to that provider, on test-connection and when the provider is built, so a stored one never fails a save of other settings;
  - at startup `StoredSettingsApplier` logs one Warning, by key name only, when the endpoint in force breaks it),
  - and every LLM client (`LlmHttpClients`, named and shared) connects through the same guard with `OutboundAddressRules.Llm` (loopback and private networks allowed, link-local and cloud metadata never; a refusal is an `AiServiceException` naming the rule).

## §1.11 Logging and response bounds of these clients

- The named HTTP clients that carry data-source or provider addresses (the API connector's, Databricks', the OpenAI, Azure OpenAI and Claude clients) are registered with `RemoveAllLoggers()`, so no request URI is logged.
- An LLM provider reads a response only up to `LlmHttpClients.MaxResponseBytes` (8 MiB; on Bedrock its own `MaxResponseBytes` bounds what Beacon decodes after the SDK has buffered the whole response, not what the SDK reads; a streamed response is held to it by the answer's text and tool calls, `LlmStreamText`, and by each payload Beacon copies or parses: every server-sent event of the HTTP providers, `LlmEventStream`, and every InvokeModel payload on Bedrock; a Converse stream's events are parsed by the SDK, so there only the text and the tool calls are bounded; what the AWS SDK reads and allocates is never bounded) and reports a failed call in Beacon's wording plus `FailureCodes.Describe` (type and code), never the provider's or the response's text.
