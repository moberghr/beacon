using System.Globalization;

namespace Beacon.AI.Services.LlmProviders;

internal enum OpenAiToolMode
{
    /// <summary>The model takes no tools on the Chat Completions API.</summary>
    None,

    Supported,

    /// <summary>The model takes tools there only while it does not reason (<c>reasoning_effort: none</c>).</summary>
    WithoutReasoning
}

/// <summary>
/// Which OpenAI models take tools on the Chat Completions API, the one Beacon uses. From GPT-5.4 on OpenAI takes them there
/// only without reasoning, and GPT-6 Astra, GPT-6.1, GPT-6.2 and GPT-6.3 only on the Responses API; Azure takes them for
/// GPT-6.1 Terra too, without reasoning. The pro, codex and deep research models answer on the Responses API alone, and the
/// search preview models take no tools. A model that is not known to take tools is reported as taking none. An Azure deployment has a free name: one that does not say its model
/// is taken to support tools.
/// </summary>
internal static class OpenAiTools
{
    private const string FineTunePrefix = "ft:";

    private static readonly string[] ReasoningModels = ["o1", "o3", "o4"];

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
                var withoutTools = IsResponsesOnly(variant)
                    || (parts[i] == "o1" && variant.FirstOrDefault() is "mini" or "preview");

                return withoutTools ? OpenAiToolMode.None : OpenAiToolMode.Supported;
            }

            if (VersionAt(parts, i) is { } version)
            {
                // What stands before the model in a deployment's name says nothing about it.
                var variant = parts[(parts[i] == "gpt" ? i + 2 : i + 1)..];

                return ModeOf(version.Major, version.Minor, variant, isAzure);
            }
        }

        return isAzure ? OpenAiToolMode.Supported : OpenAiToolMode.None;
    }

    private static OpenAiToolMode ModeOf(int major, int minor, string[] variant, bool isAzure)
    {
        if (Follows(variant, "search", "preview") || (major >= 5 && IsResponsesOnly(variant)))
        {
            return OpenAiToolMode.None;
        }

        if (major < 5 || (major == 5 && minor < 4))
        {
            return OpenAiToolMode.Supported;
        }

        // Azure documents that GPT-5 models take tools with reasoning_effort left out, and OpenAI that they need "none".
        if (major == 5)
        {
            return isAzure ? OpenAiToolMode.Supported : OpenAiToolMode.WithoutReasoning;
        }

        // The first one named is the model's; a later one is a word of the deployment's name.
        var flavor = variant.FirstOrDefault(x => x is "astra" or "sol" or "terra" or "luna");
        var withoutReasoning = (major, minor) switch
        {
            (6, 0) => flavor is "sol" or "luna",
            (6, 1) => isAzure && flavor == "terra",
            _ => false
        };

        return withoutReasoning ? OpenAiToolMode.WithoutReasoning : OpenAiToolMode.None;
    }

    // "pro" and "codex" only right after the version: later in a deployment's name they can be a word of its own.
    private static bool IsResponsesOnly(string[] variant)
    {
        return variant.FirstOrDefault() is "pro" or "codex" || Follows(variant, "deep", "research");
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
