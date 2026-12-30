using System.Globalization;
using System.Text;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>
/// A site's <c>robots.txt</c> (RFC 9309) as it applies to Beacon: the groups that name <see cref="ProductToken"/>, or
/// else the ones for every crawler. The longest matching rule decides, an <c>Allow</c> winning a tie; <c>*</c> and a final
/// <c>$</c> are understood. <c>Crawl-delay</c> is not in the RFC but is honoured. Uses no regular expressions.
/// </summary>
internal sealed class WebsiteRobots
{
    /// <summary>The name Beacon goes by in <c>robots.txt</c> and in its <c>User-Agent</c>.</summary>
    public const string ProductToken = "BeaconDocs";

    /// <summary>How much of the file is read; what follows is ignored, as the RFC allows from this size on.</summary>
    public const int MaxBytes = 500 * 1024;

    /// <summary>A site without a <c>robots.txt</c>: everything may be read.</summary>
    public static readonly WebsiteRobots AllowAll = new([], null);

    private static readonly TimeSpan MaxCrawlDelay = TimeSpan.FromDays(1);

    private readonly List<Rule> _rules;

    private WebsiteRobots(List<Rule> rules, TimeSpan? crawlDelay)
    {
        _rules = rules;
        CrawlDelay = crawlDelay;
    }

    /// <summary>The time the site asks to leave between two requests; null when it does not say.</summary>
    public TimeSpan? CrawlDelay { get; }

    public static WebsiteRobots Parse(string text)
    {
        var own = new Group();
        var any = new Group();
        var namesOwn = false;
        var namesAny = false;
        var inAgents = false;
        foreach (var raw in text.TrimStart('\uFEFF').Split(['\n', '\r']))
        {
            var comment = raw.IndexOf('#');
            var line = comment < 0 ? raw : raw[..comment];
            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                // Agent lines that follow each other name one group; the first one after a rule starts another.
                if (!inAgents)
                {
                    namesOwn = false;
                    namesAny = false;
                }

                inAgents = true;
                namesOwn |= IsOwnToken(value);
                namesAny |= value == "*";
                own.IsNamed |= namesOwn;

                continue;
            }

            var isAllow = key.Equals("allow", StringComparison.OrdinalIgnoreCase);
            var isDelay = key.Equals("crawl-delay", StringComparison.OrdinalIgnoreCase);
            if (!isAllow && !isDelay && !key.Equals("disallow", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            inAgents = false;
            if (namesOwn)
            {
                own.Add(value, isAllow, isDelay);
            }

            if (namesAny)
            {
                any.Add(value, isAllow, isDelay);
            }
        }

        var applies = own.IsNamed ? own : any;

        return new WebsiteRobots(applies.Rules, applies.CrawlDelay);
    }

    /// <summary>Whether the site lets Beacon request <paramref name="uri"/>.</summary>
    public bool Allows(Uri uri)
    {
        if (_rules.Count == 0)
        {
            return true;
        }

        var path = Normalize(uri.PathAndQuery);
        var longest = -1;
        var allowed = true;
        foreach (var rule in _rules)
        {
            if (rule.Length < longest || (rule.Length == longest && !rule.IsAllow) || !rule.Matches(path))
            {
                continue;
            }

            longest = rule.Length;
            allowed = rule.IsAllow;
        }

        return allowed;
    }

    // The product token a line names, without a version after it.
    private static bool IsOwnToken(string value)
    {
        var length = value
            .TakeWhile(x => char.IsAsciiLetter(x) || x is '-' or '_')
            .Count();

        return value.AsSpan(0, length).Equals(ProductToken, StringComparison.OrdinalIgnoreCase);
    }

    // One spelling for a path and a rule: UTF-8 percent-encoded, unreserved characters as themselves, upper-case hex.
    private static string Normalize(string path)
    {
        var text = new StringBuilder(path.Length);
        for (var i = 0; i < path.Length; i++)
        {
            var character = path[i];
            if (character == '%'
                && i + 2 < path.Length
                && byte.TryParse(path.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            {
                if (char.IsAsciiLetterOrDigit((char)value) || (char)value is '-' or '.' or '_' or '~')
                {
                    text.Append((char)value);
                }
                else
                {
                    text.Append('%').Append(value.ToString("X2", CultureInfo.InvariantCulture));
                }

                i += 2;
            }
            else if (char.IsAscii(character))
            {
                text.Append(character);
            }
            else
            {
                var isPair = char.IsHighSurrogate(character) && i + 1 < path.Length && char.IsLowSurrogate(path[i + 1]);
                foreach (var encoded in Encoding.UTF8.GetBytes(path.Substring(i, isPair ? 2 : 1)))
                {
                    text.Append('%').Append(encoded.ToString("X2", CultureInfo.InvariantCulture));
                }

                i += isPair ? 1 : 0;
            }
        }

        return text.ToString();
    }

    private sealed class Group
    {
        public List<Rule> Rules { get; } = [];

        public TimeSpan? CrawlDelay { get; private set; }

        public bool IsNamed { get; set; }

        public void Add(string value, bool isAllow, bool isDelay)
        {
            if (isDelay)
            {
                if (double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                    && double.IsFinite(seconds)
                    && seconds >= 0)
                {
                    CrawlDelay = seconds >= MaxCrawlDelay.TotalSeconds ? MaxCrawlDelay : TimeSpan.FromSeconds(seconds);
                }

                return;
            }

            // An empty rule names nothing: "Disallow:" allows everything.
            if (value.Length > 0)
            {
                Rules.Add(new Rule(Normalize(value[0] is '/' or '*' ? value : "/" + value), isAllow));
            }
        }
    }

    private sealed class Rule
    {
        private readonly string[] _parts;

        private readonly bool _isAnchored;

        public Rule(string pattern, bool isAllow)
        {
            Length = pattern.Length;
            IsAllow = isAllow;
            _isAnchored = pattern.EndsWith('$');
            _parts = (_isAnchored ? pattern[..^1] : pattern).Split('*');
        }

        public int Length { get; }

        public bool IsAllow { get; }

        // The first part starts the path, each further one is found after the one before it, and an anchored last one ends it.
        public bool Matches(string path)
        {
            if (!path.StartsWith(_parts[0], StringComparison.Ordinal))
            {
                return false;
            }

            var at = _parts[0].Length;
            if (_parts.Length == 1)
            {
                return !_isAnchored || at == path.Length;
            }

            var last = _parts.Length - 1;
            for (var i = 1; i <= last; i++)
            {
                if (i == last && _isAnchored)
                {
                    return path.Length - _parts[i].Length >= at && path.EndsWith(_parts[i], StringComparison.Ordinal);
                }

                var found = path.IndexOf(_parts[i], at, StringComparison.Ordinal);
                if (found < 0)
                {
                    return false;
                }

                at = found + _parts[i].Length;
            }

            return true;
        }
    }
}
