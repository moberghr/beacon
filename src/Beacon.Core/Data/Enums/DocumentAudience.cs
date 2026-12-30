namespace Beacon.Core.Data.Enums;

/// <summary>
/// Who the documents of a knowledge source, or a host-shipped document, are for. A retrieval call serves a set of
/// audiences (<see cref="HostDocs.DocumentAudienceScope"/>).
/// </summary>
public enum DocumentAudience
{
    /// <summary>
    /// Everyone who can read the project: the default, and hidden from a call that serves a narrower audience
    /// </summary>
    Project = 0,

    /// <summary>
    /// Also for the signed-in users of the product the project documents
    /// </summary>
    SignedIn = 1,

    /// <summary>
    /// Also for anyone, signed in or not
    /// </summary>
    Public = 2
}
