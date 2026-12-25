namespace Beacon.Core.Data.Enums;

/// <summary>
/// How a website knowledge source finds the pages it reads.
/// </summary>
public enum WebsiteReadMode
{
    /// <summary>
    /// Follows the links from the source's address to the pages at and below it
    /// </summary>
    StartUrl = 1,

    /// <summary>
    /// Reads the pages listed in the sitemap at the source's address
    /// </summary>
    Sitemap = 2
}
