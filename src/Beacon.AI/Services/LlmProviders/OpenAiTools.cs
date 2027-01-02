using System.Globalization;

namespace Beacon.AI.Services.LlmProviders;

internal enum OpenAiToolMode
{
    /// <summary>The model takes no tools; it answers on the Chat Completions API.</summary>
    None,

    /// <summary>The model takes tools on the Chat Completions API, where every request goes.</summary>
    ChatCompletions,

    /// <summary>A request that uses tools goes to the Responses API, any other to Chat Completions.</summary>
    Responses,

    /// <summary>The model answers on the Responses API alone, so every request goes there.</summary>
    ResponsesOnly
}

/// <summary>
/// Which OpenAI models take tools, and on which API. From GPT-5.4 on OpenAI takes them on Chat Completions only without
/// reasoning, and for several GPT-6 models not at all, so a request with tools goes to the Responses API, where the model
/// reasons. Azure takes them on Chat Completions for its GPT-5 models with their reasoning, and for GPT-6 as OpenAI does.
/// The pro and codex models answer on the Responses API alone. The deep research and search preview models take no tools of
/// a caller's. A model that is not known to take tools is reported as taking none. An Azure deployment has a free name: one
/// that does not say its model is taken to support tools on Chat Completions. A model added here needs its price in
/// <see cref="OpenAiPrices"/>.
/// </summary>
internal static class OpenAiTools
{
    private const string FineTunePrefix = "ft:";

    internal static readonly string[] ReasoningModels = ["o1", "o3", "o4"];

    internal static readonly string[] Gpt6Flavors = ["astra", "sol", "terra", "luna"];

    private static readonly char[] Separators = ['-', '_', ' ', '/', ':'];

    public static OpenAiToolMode ModeOf(string model, bool isAzure)
    {
        var name = model.Trim().ToLowerInvariant();
        if (name.StartsWith(FineTunePrefix, StringComparison.Ordinal))
        {
            name = name[FineTunePrefix.Length..];
        }

        var parts = name.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

        // A model id starts with the model; a deployment name may hold it anywhere.
        var candidates = isAzure ? parts.Length : Math.Min(1, parts.Length);
        for (var i = 0; i < candidates; i++)
        {
            if (ReasoningModels.Contains(parts[i]))
            {
                var variant = parts[(i + 1)..];
                if (IsDeepResearch(variant) || (parts[i] == "o1" && variant.FirstOrDefault() is "mini" or "preview"))
                {
                    return OpenAiToolMode.None;
                }

                return IsResponsesOnly(variant) ? OpenAiToolMode.ResponsesOnly : OpenAiToolMode.ChatCompletions;
            }

            if (VersionAt(parts, i) is { } version)
            {
                // What stands before the model in a deployment's name says nothing about it.
                var variant = parts[(parts[i] == "gpt" ? i + 2 : i + 1)..];

                return ModeOf(version.Major, version.Minor, variant, isAzure);
            }
        }

        return isAzure ? OpenAiToolMode.ChatCompletions : OpenAiToolMode.None;
    }

    private static OpenAiToolMode ModeOf(int major, int minor, string[] variant, bool isAzure)
    {
        if (Follows(variant, "search", "preview") || (major >= 5 && IsDeepResearch(variant)))
        {
            return OpenAiToolMode.None;
        }

        if (major == 5 && IsResponsesOnly(variant))
        {
            return OpenAiToolMode.ResponsesOnly;
        }

        if (major < 5 || (major == 5 && (minor < 4 || isAzure)))
        {
            return OpenAiToolMode.ChatCompletions;
        }

        return major == 5 || (major == 6 && variant.Any(x => Gpt6Flavors.Contains(x)))
            ? OpenAiToolMode.Responses
            : OpenAiToolMode.None;
    }

    // "pro" and "codex" only right after the version: later in a deployment's name they can be a word of its own.
    private static bool IsResponsesOnly(string[] variant)
    {
        return variant.FirstOrDefault() is "pro" or "codex";
    }

    private static bool IsDeepResearch(string[] variant)
    {
        return Follows(variant, "deep", "research");
    }

    private static bool Follows(string[] parts, string first, string second)
    {
        return parts
            .Zip(parts.Skip(1))
            .Contains((first, second));
    }

    // "gpt-6.2-sol", "gpt6.2-sol", "gpt-4o", and Azure's "gpt-35-turbo".
    private static (int Major, int Minor)? VersionAt(string[] parts, int index)
    {
        if (!parts[index].StartsWith("gpt", StringComparison.Ordinal))
        {
            return null;
        }

        var version = parts[index].Length > 3 ? parts[index][3..] : parts.Skip(index + 1).FirstOrDefault() ?? string.Empty;
        if (version.StartsWith("35", StringComparison.Ordinal))
        {
            return (3, 5);
        }

        var numbers = version.Split('.');
        if (LeadingNumber(numbers[0]) is not { } major)
        {
            return null;
        }

        return (major, numbers.Length > 1 ? LeadingNumber(numbers[1]) ?? 0 : 0);
    }

    private static int? LeadingNumber(string text)
    {
        var digits = new string(text.TakeWhile(char.IsAsciiDigit).Take(3).ToArray());

        return digits.Length == 0 ? null : int.Parse(digits, CultureInfo.InvariantCulture);
    }
}
