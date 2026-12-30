using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.Worker.Hosting;

/// <summary>
/// What a worker (<c>AddBeaconWorker</c>) does once, before any hosted service of the process starts, so before a job
/// runner takes its first job. It is no background work. It compares the settings that must match the web host with what
/// the web host stored: an encryption key that reads none of the stored values fails the start, one that reads only some,
/// and user management or an approval workflow that is off while the database shows its use, are logged as Warnings. It applies the settings an
/// Admin stored (the base URL and the LLM configuration), as the web host does at its start. And it logs the
/// settings in effect once, by name, to compare with the web host's. A database that cannot be read is a Warning, never a
/// failed start, and the database checks together take at most <see cref="Timeout"/>.
/// </summary>
internal sealed class BeaconWorkerStartup(
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<BeaconContext> contextFactory,
    IEncryptionService encryptionService,
    IBeaconRequestPrincipal requestPrincipal,
    BeaconConfiguration configuration,
    IOptions<ProjectAuthorizationOptions> projectAuthorization,
    ILogger<BeaconWorkerStartup> logger) : IHostedLifecycleService
{
    internal static readonly EventId SettingsEvent = new(9135, "BeaconWorkerSettings");
    internal static readonly EventId MismatchEvent = new(9136, "BeaconWorkerSettingsMismatch");
    internal static readonly EventId UncheckedEvent = new(9137, "BeaconWorkerSettingsUnchecked");

    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Enough stored values to tell a damaged value from a wrong key, newest first.
    private const int SampledValues = 50;

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (requestPrincipal is not NoRequestPrincipal)
        {
            throw new InvalidOperationException(
                "A process registered with AddBeaconWorker serves no request, but a request principal is registered (IBeaconRequestPrincipal): use AddBeacon in a process that serves Beacon.");
        }

        LogSettings();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        await RunCheckAsync("the encryption key", CheckEncryptionKeyAsync, timeout.Token, cancellationToken);
        await RunCheckAsync("the code options", CheckCodeOptionsAsync, timeout.Token, cancellationToken);
        await RunCheckAsync("the stored Admin settings", ApplyStoredSettingsAsync, timeout.Token, cancellationToken);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // A step that cannot read the database leaves the worker's own configuration in force; a mismatch it proves stops the start.
    private async Task RunCheckAsync(string subject, Func<CancellationToken, Task> check, CancellationToken token, CancellationToken stopping)
    {
        try
        {
            await check(token);
        }
        catch (Exception ex) when (ex is not BeaconWorkerMismatchException && !stopping.IsCancellationRequested)
        {
            logger.LogWarning(
                UncheckedEvent,
                "The worker could not check or apply {Subject} at startup ({Failure}); it starts with its own configuration",
                subject,
                FailureCodes.Describe(ex));
        }
    }

    // Names, switches and counts only, never a key or a value.
    private void LogSettings()
    {
        var approvals = configuration.ApprovalWorkflow;
        logger.LogInformation(
            SettingsEvent,
            "Beacon worker settings, to compare with the web host's: user management {UserManagement}, approval workflow {ApprovalWorkflow} (approved version to run {RequireApprovedVersionToRun}, migration jobs {CoversMigrationJobs}, custom SQL rules {CoversCustomSqlRules}, recipient destinations {CoversRecipientDestinations}, data source connections {CoversDataSourceConnections}), project membership required {RequireProjectMembership}, AI {UseAI}",
            configuration.UserManagement.Enabled,
            approvals.Enabled,
            approvals.RequireApprovedVersionToRun,
            approvals.CoversMigrationJobs,
            approvals.CoversCustomSqlRules,
            approvals.CoversRecipientDestinations,
            approvals.CoversDataSourceConnections,
            projectAuthorization.Value.RequireProjectMembership,
            configuration.UseAI);
    }

    private async Task CheckEncryptionKeyAsync(CancellationToken cancellationToken)
    {
        // A host's own encryption service says nothing about which key reads a value.
        if (encryptionService is not EncryptionService encryption)
        {
            return;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var connections = await SampledConnections(context).ToListAsync(cancellationToken);
        var settings = await SampledSettings(context).ToListAsync(cancellationToken);
        var stored = connections
            .Concat(settings)
            .Where(x => !string.IsNullOrEmpty(x))
            .ToList();
        var unreadable = stored.Count(x => encryption.Identify(x) == EncryptionService.KeyMatch.None);
        if (unreadable == 0)
        {
            return;
        }

        if (unreadable == stored.Count)
        {
            throw new BeaconWorkerMismatchException(
                $"None of the {stored.Count} stored encrypted values checked can be read with this worker's encryption key. "
                + $"Give it the web host's Beacon:EncryptionKey, {ServiceConfiguration.PreviousEncryptionKeysKey} and {ServiceConfiguration.AllowLegacyCbcKey}.");
        }

        logger.LogWarning(
            MismatchEvent,
            "{Unreadable} of {Checked} stored encrypted values cannot be read with this worker's encryption keys: compare Beacon:EncryptionKey, {PreviousKeys} and {AllowLegacyCbc} with the web host's",
            unreadable,
            stored.Count,
            ServiceConfiguration.PreviousEncryptionKeysKey,
            ServiceConfiguration.AllowLegacyCbcKey);
    }

    // What the web host stored shows an option it has on. The reverse cannot be told, and a leftover of an option it has
    // since turned off looks the same, so these are Warnings.
    private async Task CheckCodeOptionsAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        if (!configuration.UserManagement.Enabled && await context.Users.AnyAsync(cancellationToken))
        {
            logger.LogWarning(
                MismatchEvent,
                "User management is off in this worker while users are stored: if the web host manages users, turn it on here too, or work of an owner without a stored user runs as the system");
        }

        if (!configuration.ApprovalWorkflow.Enabled && await HasPendingApprovalsAsync(context, cancellationToken))
        {
            logger.LogWarning(
                MismatchEvent,
                "The approval workflow is off in this worker while changes wait for approval: if the web host has it on, turn it on here with the same options, or jobs run and deliver what was not approved");
        }
    }

    private async Task ApplyStoredSettingsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<StoredSettingsApplier>().ApplyAsync(cancellationToken);
    }

    internal static IQueryable<string?> SampledConnections(BeaconContext context)
    {
        return context.DataSources
            .OrderByDescending(x => x.Id)
            .Select(x => (string?)x.EncryptedConnectionData)
            .Take(SampledValues);
    }

    internal static IQueryable<string?> SampledSettings(BeaconContext context)
    {
        return context.AppSettings
            .Where(x => x.IsSensitive)
            .Where(x => x.Value != null)
            .OrderByDescending(x => x.Id)
            .Select(x => x.Value)
            .Take(SampledValues);
    }

    private static async Task<bool> HasPendingApprovalsAsync(BeaconContext context, CancellationToken cancellationToken)
    {
        var changePending = await context.ChangeApprovalRequests
            .Where(x => x.Status == ApprovalStatus.Pending)
            .AnyAsync(cancellationToken);

        return changePending || await context.QueryApprovalRequests
            .Where(x => x.Status == ApprovalStatus.Pending)
            .AnyAsync(cancellationToken);
    }
}

/// <summary>A setting of a worker does not match what the web host stored, so the worker must not start.</summary>
internal sealed class BeaconWorkerMismatchException(string message) : InvalidOperationException(message);
