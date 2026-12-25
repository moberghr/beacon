namespace Beacon.Core.Models;

/// <summary>
/// A request's input is outside what Beacon accepts (too long, too many): answers HTTP 400 with the message, which is
/// written for the caller and never quotes the input.
/// </summary>
public sealed class BeaconValidationException : BeaconException
{
    public BeaconValidationException(string message) : base(message)
    {
    }

    /// <param name="message">What the caller did wrong, without quoting it.</param>
    /// <param name="code">Which rule refused it, for a caller that tells refusals apart (snake_case, no input).</param>
    public BeaconValidationException(string message, string code) : base(message)
    {
        Code = code;
    }

    /// <summary>The rule that refused the input, answered as the problem's <c>code</c>; null when it has none.</summary>
    public string? Code { get; }
}
