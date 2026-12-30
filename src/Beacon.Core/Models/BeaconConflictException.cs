namespace Beacon.Core.Models;

/// <summary>
/// A valid request that conflicts with how the deployment is set up (for example project membership the host manages):
/// HTTP 409 with the message.
/// </summary>
public sealed class BeaconConflictException : BeaconException
{
    public BeaconConflictException(string message) : base(message)
    {
    }

    /// <param name="message">What the request conflicts with.</param>
    /// <param name="code">Which conflict it is, for a caller that tells them apart (snake_case, no input).</param>
    public BeaconConflictException(string message, string code) : base(message)
    {
        Code = code;
    }

    public BeaconConflictException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>The conflict, answered as the problem's <c>code</c>; null when it has none.</summary>
    public string? Code { get; }
}
