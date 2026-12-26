using Beacon.Core.Data.Enums;
using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.AdminSettings;

internal sealed class GetAdminSettingsHandler(IAppSettingsService settingsService, StoredSettingsConvergence? convergence = null)
    : IRequestHandler<GetAdminSettingsQuery, GetAdminSettingsResult>
{
    public async Task<GetAdminSettingsResult> HandleAsync(GetAdminSettingsQuery request, CancellationToken cancellationToken)
    {
        // Settings another replica saved are shown (and applied here) within the convergence's check interval.
        if (convergence != null)
        {
            await convergence.EnsureCurrentAsync(cancellationToken);
        }

        var settings = await settingsService.GetSettingsAsync(cancellationToken);
        var history = await settingsService.GetHistoryAsync(null, cancellationToken);

        var entries = history
            .Select(x =>
                new AdminSettingHistoryEntry(
                    x.SettingKey,
                    x.OldValue,
                    x.NewValue,
                    x.ChangedAt,
                    x.ChangedByUserId))
            .ToList();

        // Mask sensitive secrets — write-only — never echo back the stored value.
        var view = new AdminSettingsView(
            settings.BaseUrl,
            settings.LlmProvider,
            !string.IsNullOrEmpty(settings.LlmApiKey),
            !string.IsNullOrEmpty(settings.LlmEndpoint),
            settings.LlmRegion,
            !string.IsNullOrEmpty(settings.LlmSessionToken),
            !string.IsNullOrEmpty(settings.LlmAwsAccessKeyId),
            !string.IsNullOrEmpty(settings.LlmAwsSecretAccessKey),
            settings.LlmBedrockAuthMode,
            settings.LlmModel,
            settings.LlmFastModel,
            settings.LlmMaxConcurrentRequests,
            settings.LlmTokensPerMinute,
            settings.LlmRequestsPerMinute,
            settings.LlmMonthlyBudget)
        {
            LlmRateLimitsEnabled = settings.LlmRateLimitsEnabled,
        };

        return new GetAdminSettingsResult(view, entries);
    }
}

/// <summary>The admin settings, secrets masked (whether each is set), and their change history. For an Auditor or a SecurityAdmin.</summary>
[ProjectScopeExempt("gated by the Auditor and SecurityAdmin permissions: settings with secrets masked, no project data", Policy = BeaconPermissions.AuditorOrSecurityAdminPolicy)]
public record GetAdminSettingsQuery : IRequest<GetAdminSettingsResult>;

public record GetAdminSettingsResult(AdminSettingsView Settings, List<AdminSettingHistoryEntry> History);

public record AdminSettingsView(
    string? BaseUrl,
    AiProvider? LlmProvider,
    bool LlmApiKeySet,
    bool LlmEndpointSet,
    string? LlmRegion,
    bool LlmSessionTokenSet,
    bool LlmAwsAccessKeyIdSet,
    bool LlmAwsSecretAccessKeySet,
    BedrockAuthMode LlmBedrockAuthMode,
    string? LlmModel,
    string? LlmFastModel,
    int LlmMaxConcurrentRequests,
    int LlmTokensPerMinute,
    int LlmRequestsPerMinute,
    decimal LlmMonthlyBudget)
{
    /// <summary>Whether the requests and tokens per minute are enforced. The monthly budget is recorded, never enforced.</summary>
    public bool LlmRateLimitsEnabled { get; init; }
}

public record AdminSettingHistoryEntry(
    string SettingKey,
    string? OldValue,
    string? NewValue,
    DateTime ChangedAt,
    string? ChangedByUserId);
