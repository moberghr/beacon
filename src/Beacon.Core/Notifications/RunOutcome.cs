using Beacon.Core.Data.Enums;

namespace Beacon.Core.Notifications;

/// <summary>How a stored run reads at a glance, as the Home status rail and the query list's run strip draw it.</summary>
internal static class RunOutcome
{
    public const string Ok = "ok";

    public const string Warn = "warn";

    public const string Crit = "crit";

    public static string Of(NotificationStatus status) => status switch
    {
        NotificationStatus.Failed => Crit,
        NotificationStatus.Timeout => Crit,
        // A skipped run did not run (its owner may no longer run it): worth a look, not a failure.
        NotificationStatus.Skipped => Warn,
        // Everything else (Sent / Silenced / NoResults / BelowThreshold / Created) is a
        // healthy execution. The beacon ran; whether it alerted is a separate concern.
        _ => Ok,
    };
}
