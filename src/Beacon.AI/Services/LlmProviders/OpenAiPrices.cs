namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// What OpenAI charges per million tokens, in US dollars: the Standard rates for requests of up to 272,000 input tokens.
/// Output includes the reasoning tokens, which OpenAI counts and bills as output. An id is matched whole, or with the date
/// of a snapshot after it, so a new model never takes the price of one whose name it starts with.
/// </summary>
/// <remarks>
/// Taken on 2027-01-02 from https://developers.openai.com/api/docs/pricing; the models that list no longer shows, from their
/// own pages under https://developers.openai.com/api/docs/models. Add or change a price from there only.
/// </remarks>
internal static class OpenAiPrices
{
    private const string FineTunePrefix = "ft:";

    internal static readonly IReadOnlyDictionary<string, TokenPrice> Models = new Dictionary<string, TokenPrice>(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-6.3-astra"] = new(8.00m, 40.00m),
        ["gpt-6.2-astra"] = new(8.00m, 40.00m),
        ["gpt-6.2-sol"] = new(2.00m, 10.00m),
        ["gpt-6.1-sol"] = new(2.00m, 10.00m),
        ["gpt-6.1-terra"] = new(1.00m, 5.00m),
        ["gpt-6-astra"] = new(10.00m, 50.00m),
        ["gpt-6-sol"] = new(2.00m, 10.00m),
        ["gpt-6-luna"] = new(0.10m, 0.50m),
        ["gpt-5.6"] = new(5.00m, 30.00m),
        ["gpt-5.6-sol"] = new(5.00m, 30.00m),
        ["gpt-5.6-terra"] = new(2.00m, 12.00m),
        ["gpt-5.6-luna"] = new(0.20m, 1.20m),
        ["gpt-5.5"] = new(5.00m, 30.00m),
        ["gpt-5.5-pro"] = new(30.00m, 180.00m),
        ["gpt-5.4"] = new(2.50m, 15.00m),
        ["gpt-5.4-pro"] = new(30.00m, 180.00m),
        ["gpt-5.4-mini"] = new(0.75m, 4.50m),
        ["gpt-5.4-nano"] = new(0.20m, 1.25m),
        ["gpt-5.3-codex"] = new(1.75m, 14.00m),
        ["gpt-5.2"] = new(1.75m, 14.00m),
        ["gpt-5.2-pro"] = new(21.00m, 168.00m),
        ["gpt-5.1"] = new(1.25m, 10.00m),
        ["chat-latest"] = new(5.00m, 30.00m),
        ["gpt-4.1"] = new(2.00m, 8.00m),
        ["gpt-4.1-mini"] = new(0.40m, 1.60m),
        ["gpt-4o"] = new(2.50m, 10.00m),
        ["gpt-4o-mini"] = new(0.15m, 0.60m),

        // From the models' own pages.
        ["gpt-6.2-cyber"] = new(40.00m, 200.00m),
        ["gpt-6-cyber"] = new(20.00m, 100.00m),
        ["gpt-5.6-cyber"] = new(12.50m, 75.00m),
        ["gpt-5.2-codex"] = new(1.75m, 14.00m),
        ["gpt-5.1-codex"] = new(1.25m, 10.00m),
        ["gpt-5.1-codex-max"] = new(1.25m, 10.00m),
        ["gpt-5.1-codex-mini"] = new(0.25m, 2.00m),
        ["gpt-5"] = new(1.25m, 10.00m),
        ["gpt-5-pro"] = new(15.00m, 120.00m),
        ["gpt-5-codex"] = new(1.25m, 10.00m),
        ["gpt-5-mini"] = new(0.25m, 2.00m),
        ["gpt-5-nano"] = new(0.05m, 0.40m),
        ["gpt-4.1-nano"] = new(0.10m, 0.40m),
        ["gpt-4-turbo"] = new(10.00m, 30.00m),
        ["gpt-4"] = new(30.00m, 60.00m),
        ["gpt-3.5-turbo"] = new(0.50m, 1.50m),
        ["o4-mini"] = new(1.10m, 4.40m),
        ["o3"] = new(2.00m, 8.00m),
        ["o3-pro"] = new(20.00m, 80.00m),
        ["o3-mini"] = new(1.10m, 4.40m),
        ["o1"] = new(15.00m, 60.00m),
        ["o1-pro"] = new(150.00m, 600.00m)
    };

    // A fine-tuned model costs more than its base model.
    private static readonly Dictionary<string, TokenPrice> FineTuned = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-4.1"] = new(3.00m, 12.00m),
        ["gpt-4.1-mini"] = new(0.80m, 3.20m),
        ["gpt-4o"] = new(3.75m, 15.00m),
        ["gpt-4o-mini"] = new(0.30m, 1.20m)
    };

    /// <summary>The price of <paramref name="model"/>; null when the list has none.</summary>
    public static TokenPrice? Of(string model)
    {
        var name = model.Trim();
        if (!name.StartsWith(FineTunePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Models.GetValueOrDefault(WithoutDate(name));
        }

        // ft:<base model>:<organisation>:<name>:<id>
        return FineTuned.GetValueOrDefault(WithoutDate(name.Split(':')[1]));
    }

    // "gpt-5.5-2026-04-23" and "gpt-3.5-turbo-0125" are snapshots of the model before the date.
    private static string WithoutDate(string name)
    {
        var parts = name.Split('-');
        var end = parts.Length;
        while (end > 1 && IsPartOfADate(parts[end - 1]))
        {
            end--;
        }

        return string.Join('-', parts[..end]);
    }

    // Two digits or four: the "5" of "gpt-5" is the model's.
    private static bool IsPartOfADate(string part)
    {
        return part.Length is 2 or 4 && part.All(char.IsAsciiDigit);
    }
}

/// <summary>US dollars per million tokens.</summary>
internal sealed record TokenPrice(decimal Input, decimal Output);
