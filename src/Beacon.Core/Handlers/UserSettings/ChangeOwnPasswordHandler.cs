using Beacon.Core.Authorization;
using Beacon.Core.Services;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.UserSettings;

internal sealed class ChangeOwnPasswordHandler(
    IBeaconUserContext userContext,
    IUserManagementService userManagement)
    : IRequestHandler<ChangeOwnPasswordCommand, Unit>
{
    public async Task<Unit> HandleAsync(ChangeOwnPasswordCommand request, CancellationToken cancellationToken)
    {
        if (!userContext.IsAuthenticated || string.IsNullOrEmpty(userContext.UserName))
        {
            throw new InvalidOperationException("No authenticated user.");
        }

        var user = await userManagement.GetUserByUserNameAsync(userContext.UserName, cancellationToken)
            ?? throw new InvalidOperationException("Current user not found.");

        if (!user.IsInternalUser)
        {
            throw new InvalidOperationException("Only internal users can change passwords here.");
        }

        var response = await userManagement.ChangePasswordAsync(
            user.Id,
            request.CurrentPassword,
            request.NewPassword,
            cancellationToken);

        if (!response.Success)
        {
            throw new InvalidOperationException(response.Message);
        }

        return Unit.Value;
    }
}

[ProjectScopeExempt("owner-scoped: the caller's own settings")]
public record ChangeOwnPasswordCommand(string CurrentPassword, string NewPassword) : IRequest<Unit>
{
    // The compiler-generated ToString prints every member; the secrets are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"CurrentPassword = {RedactedPrint.Of(CurrentPassword)}, NewPassword = {RedactedPrint.Of(NewPassword)}");

        return true;
    }
}
