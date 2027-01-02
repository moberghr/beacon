---
paths:
  - "src/Beacon.Connector.*/**"
  - "src/Shared/SqlClient/**"
  - "src/Beacon.Core/HostData/**"
  - "src/Beacon.Core/Services/Providers/**"
  - "src/Beacon.Core/Services/{EncryptionKeyRequirements,EncryptionService,StoredValueReEncryptionService}*.cs"
  - "src/Beacon.Core/Services/DatabaseMetadataService.cs"
  - "src/Beacon.Core/Helpers/DbConnectionFactory.cs"
  - "src/Beacon.Core/Handlers/DataSources/**"
  - "src/Beacon.Core/Services/*DataSource*.cs"
  - "src/Beacon.Core/Models/DataSource*.cs"
  - "src/Beacon.Core/Configuration/*DataSource*.cs"
  - "src/Beacon.Api/{DataSourceTransportStartupWarning,EncryptionKeyStartupWarnings}.cs"
  - "src/Beacon.SampleProject/Warp/Jobs/EncryptionJobs.cs"
  - "src/Beacon.Tests/Unit/{DataSourceTransport,HostData,DataSourceDisable}/**"
---

# Data-source connections: keys, transport, driver options

> §1.1 in detail — encryption key, TLS, driver options, rotation and disable. Loads when you open a connector, the resolver, a data-source handler or the encryption service.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.
> Connection approvals (§1.1): `security-change-approvals.md`. Outbound HTTP of the API and Databricks connectors: `security-outbound-http.md`.

## §1.1 Encryption key

- The key is checked at startup in every environment (`EncryptionKeyRequirements`: base64 of at least 32 random bytes — not printable text, at least 16 distinct byte values — never a published value or a `${...}` placeholder; the message never contains it).
- A replaced key moves to `Beacon:PreviousEncryptionKeys` (decrypt only, never strength-checked, never used to encrypt);
  - values move to the current key when next saved or through `IStoredValueReEncryptionService` (conditional writes, run as a background job — the sample host's `ReEncryptStoredValuesJob`, enqueued at every start — never inline in startup), which also rewrites legacy v1 (unauthenticated AES-CBC) values in the v2 format and counts them (`LegacyFormat`);
  - v1 stays readable only while `Beacon:Encryption:AllowLegacyCbc` is on (default on, first read logged once).
- `Beacon:Mcp:CallerHashKey` keeps MCP caller hashes stable across a key change.
- Never weaken the check, write with a previous key, or log a key (previous keys are logged by their position only).

## §1.1 Transport

- **Transport:** every data-source connection must authenticate the server over TLS, judged by the connector's `IDataSourceTransportInspector` (registered by its `Add{Engine}Connector()`, parsing with the driver's own builder: PostgreSQL/MySQL `VerifyFull`, SQL Server/Synapse `Encrypt` Mandatory|Strict without `TrustServerCertificate`, Snowflake no `insecureMode`/non-`ENABLED` `certRevocationCheckMode`/non-https `scheme`, API https URLs; Databricks/BigQuery/CloudWatch pass; a type without an inspector is never verified).
- `IDataSourceTransportPolicy` refuses a new or changed connection on create, update and test-connection (`DataSourceTransportException`, naming the option, never a value);
  - a stored one is checked where it becomes a live string (`IDataSourceConnectionResolver`: `GetConnectionString` for database readers, `GetConnectionData` for the JSON connectors, `GetWriteConnectionString` for the migration writer only; nothing else decrypts `EncryptedConnectionData` to connect, pinned by `StoredConnectionPathTests`): one Warning per source per process, or a refusal under `Beacon:DataSources:Transport:EnforceOnExisting`;
  - `AllowInsecure` lifts it (dev hosts only, startup Warning outside Development).
- Never disable certificate validation in code or docs, and a new connection path must go through the resolver or the policy.
- Host-managed strings are checked as stored ones (Warning, or refusal under `EnforceOnExisting`), never refused as new.

## §1.1 Driver options and hosts

- **Driver options and hosts:** the same policy also runs each connector's `IDataSourceConnectionOptionInspector` (registered next to its transport inspector):
  - options that read host files, load code or run settings on connect, sign in interactively, or leak values (MySQL `AllowLoadLocalInfile`/interceptors, PostgreSQL `Options`/`Passfile`/`Include Error Detail`, SQL Server `AttachDBFilename`/interactive `Authentication`, Snowflake `client_config_file`, BigQuery credential JSON other than `service_account`, a Databricks `Host` that is not a bare host name, …) are refused (`AllowInsecure` lifts them),
  - and options that sign in as the Beacon host (integrated/Kerberos security, managed/workload/default identities, AWS profile or IAM role, BigQuery ADC, certificate stores, client certificate and key files on the host (Npgsql `SSL Certificate`/`SSL Key`/`SSL Password`, MySql.Data a `.pfx` `CertificateFile` (= `SslCa`, which the driver loads as a client certificate by that extension)/`CertificatePassword`/`SslCert`/`SslKey`; a CA file that only verifies the server — `Root Certificate`, a non-`.pfx` `SslCa`, SqlClient `ServerCertificate` — is accepted), local sockets/pipes, PostgreSQL/MySQL without a password, a PostgreSQL `Require Auth` admitting GSS/SSPI) are refused unless `Beacon:DataSources:AllowHostCredentials` (the pinned MySql.Data has no SSH tunnel options: its builder refuses them, so the connection is unreadable and refused);
  - `Beacon:DataSources:AllowedHosts` (empty = unrestricted, never lifted by `AllowInsecure`) must list every host the connection names (Snowflake's account host composed as the driver does, its OAuth URLs, the BigQuery key's `token_uri` host),
  - a host that is not a bare ASCII host name or IP address (`DataSourceHostName`, IPs compared canonically, resolved addresses not pinned — the list matches names; the HTTP connectors' connect-time check in `security-outbound-http.md` judges addresses) matches nothing,
  - and a connection whose hosts cannot be told is refused while it is set.
- Same new/stored split as the transport check (`DataSourceTransportException` naming the option; stored = one Warning, refusal under `EnforceOnExisting`); a host-managed source gets the host list only, never the option check.
- The BigQuery client is built from a service account key only (`CredentialFactory.FromJson<ServiceAccountCredential>`) whose `token_uri`, `universe_domain` and other URLs are Google's, whatever the policy says.
- The PostgreSQL connector opens a connection carrying a password or client certificate with `Require Auth=!GSS,!SSPI` and `GSS Encryption Mode=Disable` unless it sets them; MySql.Data cannot refuse a server's plugin switch (Windows plugin on a Windows host is the residual).

## §1.1 Rotation and disable

- **Rotation and disable:** credentials are replaced in place with `PUT /data-sources/{id}` (`UpdateDataSourceCommand`, DataSourceAdmin;
  - a null or empty connection keeps the stored one, which is never returned;
  - a change of engine, host, port or database, or a target the inspector cannot read, needs `confirmTargetChange` (409 otherwise) and clears the sampled column values in the same save;
  - the old driver pool is emptied through `DbConnectionFactory.ClearPool`).
- A disabled source (`DataSource.DisabledTime`, `PUT /data-sources/{id}/enabled`) makes no connection: every resolver path refuses it FIRST with `DataSourceDisabledException` (generic message), before decrypting or the transport check;
  - `ConfiguredDatabaseResolver` lets that refusal propagate like the transport one (never a cross-database verdict), and a subscription run on it is recorded failed with `NotificationFailureReasons.DataSourceDisabled`.
- Rotation and disable are both immediate (no second approval) and staged security events (`credentials_rotated`/`data_source_updated` with `targetChanged`, `data_source_disabled`/`data_source_enabled`), never a value.
