using Beacon.Core.Data.Entities.Base;

namespace Beacon.Core.Data.Entities;

/// <summary>
/// Represents a user in the Beacon system.
/// Supports both internal users (password stored in Beacon) and external users (authenticated via JWT/OAuth).
/// </summary>
public class BeaconUser : ArchivableBaseEntity
{
    /// <summary>
    /// Unique external identifier for the user.
    /// For internal users, this is a generated GUID.
    /// For external users, this matches the 'sub' claim from JWT or OAuth provider.
    /// </summary>
    public string ExternalId { get; set; } = null!;

    public string? IdentityProvider { get; set; }

    /// <summary>
    /// Username used for authentication (internal users) or display (external users).
    /// </summary>
    public string UserName { get; set; } = null!;

    /// <summary>
    /// User's email address.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// Display name for the user.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// True if this user authenticates with a password stored in Beacon.
    /// False if this user is authenticated externally (JWT/OAuth).
    /// </summary>
    public bool IsInternalUser { get; set; }

    /// <summary>
    /// Hashed password for internal users. Null for external users.
    /// </summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// Salt used for password hashing. Null for external users.
    /// </summary>
    public string? PasswordSalt { get; set; }

    /// <summary>
    /// True if this user has super admin privileges.
    /// Super admins can manage all users and have full system access.
    /// </summary>
    public bool IsSuperAdmin { get; set; }

    /// <summary>
    /// Whether the user account is enabled.
    /// Disabled users cannot log in.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Timestamp of the user's last successful login.
    /// </summary>
    public DateTime? LastLoginAt { get; set; }

    /// <summary>
    /// The generation of this user's API keys. Disabling, archiving and re-enabling the user advance it in the same
    /// save that revokes their keys; a key works only while its <see cref="ApiKeyCredential.OwnerGeneration"/> equals
    /// it, so a key approved before such a change and stored after it never works.
    /// </summary>
    public int ApiKeyGeneration { get; set; }

    /// <summary>
    /// A random value every sign-in session of this user carries; a session whose value is no longer this one is signed
    /// out when it is next revalidated. Changed by a password change or reset, enabling or disabling, archiving, a role
    /// change, a change of the user name or e-mail address, and "sign out everywhere". Null until it first changes: a
    /// session carrying no value matches it.
    /// </summary>
    public string? SecurityStamp { get; set; }

    /// <summary>
    /// Set (UTC) when the user is signed out everywhere: a bearer token for this user issued before it (by its <c>iat</c>
    /// claim, with no clock-skew allowance) is refused, and so is one without an <c>iat</c>. Null (the default, and every
    /// user from before it was recorded) refuses no token by its issue time.
    /// </summary>
    public DateTime? TokensValidAfter { get; set; }

    /// <summary>
    /// The issue time of the newest token the identity-provider access mappings were applied from. A token issued
    /// before it changes no role or membership, so an older token that is still valid cannot grant back what a newer
    /// one removed. Null until the first reconciliation.
    /// </summary>
    public DateTime? ExternalAccessTokenIssuedAt { get; set; }

    /// <summary>
    /// When (UTC) the host user resolver (<see cref="Authentication.IBeaconHostUserResolver"/>) disabled this user, because
    /// the host said they may not use Beacon. Only a user it disabled is enabled again by it. Null for a user it did not
    /// disable, and once a person changes the enabled state in Beacon.
    /// </summary>
    public DateTime? HostDisabledTime { get; set; }

    /// <summary>
    /// The user must choose a new password before they can sign in: set when an administrator chooses their password (a
    /// new internal user, a password reset), cleared when the user sets their own. False for every user that existed
    /// before the flag.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>
    /// Wrong passwords sent for this user since their last successful password sign-in or lockout
    /// (<c>Beacon:RateLimits:Lockout</c>), starting again at one when the previous one is a lockout duration old. Not
    /// counted while the user is locked out.
    /// </summary>
    public int FailedSignInCount { get; set; }

    /// <summary>
    /// Until when (UTC) this user's password sign-in is refused after too many wrong passwords, whatever password is sent;
    /// null or past when the user is not locked out. Cleared by a successful sign-in after it and by a password reset.
    /// </summary>
    public DateTime? LockoutEndTime { get; set; }

    /// <summary>
    /// When (UTC) the last wrong password counted in <see cref="FailedSignInCount"/> was sent; null when none is counted. A
    /// wrong password sent a lockout duration or more after it starts the count again.
    /// </summary>
    public DateTime? LastFailedSignInTime { get; set; }

    /// <summary>
    /// Roles assigned to this user.
    /// </summary>
    public List<BeaconUserRole> UserRoles { get; set; } = new();
}
