using System.Globalization;
using System.Text;
using System.Xml;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>One page a sitemap lists, as written there, and when it says the page last changed.</summary>
internal sealed record WebsiteSitemapEntry(string Location, DateTime? LastModifiedUtc)
{
    public override string ToString() => nameof(WebsiteSitemapEntry);
}

/// <summary>
/// A sitemap file: the pages it lists (<c>urlset</c>) or the further sitemap files (<c>sitemapindex</c>). Read forward only,
/// with DTDs prohibited and no resolver. <see cref="IsCut"/> when it holds more entries than were asked for.
/// </summary>
internal sealed record WebsiteSitemap(IReadOnlyList<WebsiteSitemapEntry> Pages, IReadOnlyList<string> Sitemaps, bool IsCut)
{
    /// <summary>Reads at most <paramref name="maxEntries"/> entries; anything but a sitemap is <see cref="WebsiteFailureKind.Malformed"/>.</summary>
    public static WebsiteSitemap Parse(byte[] content, int maxEntries)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };
        try
        {
            using var stream = new MemoryStream(content, false);
            using var reader = XmlReader.Create(stream, settings);

            return Read(reader, maxEntries);
        }
        catch (XmlException)
        {
            throw WebsiteRequestException.Malformed();
        }
    }

    // Root (urlset or sitemapindex) > entry (url or sitemap) > loc and lastmod. Only these three levels count: an image or a
    // video inside an entry has a loc of its own, one level deeper.
    private static WebsiteSitemap Read(XmlReader reader, int maxEntries)
    {
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName is not ("urlset" or "sitemapindex"))
        {
            throw WebsiteRequestException.Malformed();
        }

        var isIndex = reader.LocalName == "sitemapindex";
        var pages = new List<WebsiteSitemapEntry>();
        var sitemaps = new List<string>();
        var location = new StringBuilder();
        var modified = new StringBuilder();
        StringBuilder? field = null;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.Depth == 1:
                    location.Clear();
                    modified.Clear();
                    break;
                case XmlNodeType.Element when reader.Depth == 2:
                    field = reader.LocalName switch
                    {
                        "loc" => location,
                        "lastmod" => modified,
                        _ => null
                    };
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when reader.Depth == 3 && field?.Length <= WebsiteAddress.MaxLength:
                    field.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when reader.Depth == 1 && location.Length > 0:
                    if (pages.Count + sitemaps.Count >= maxEntries)
                    {
                        return new WebsiteSitemap(pages, sitemaps, true);
                    }

                    if (isIndex)
                    {
                        sitemaps.Add(location.ToString().Trim());
                    }
                    else
                    {
                        pages.Add(new WebsiteSitemapEntry(location.ToString().Trim(), TimeOf(modified.ToString().Trim())));
                    }

                    break;
            }
        }

        return new WebsiteSitemap(pages, sitemaps, false);
    }

    private static DateTime? TimeOf(string value)
    {
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time.UtcDateTime
            : null;
    }
}
