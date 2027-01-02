using System.Net;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Models.Ai;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// The OpenAI price table: every model the provider knows by name (<see cref="OpenAiTools"/>) has a price, and a model
/// without one is recorded at the default rate with its cost marked as an estimate.
/// </summary>
[TestFixture]
public class OpenAiPricesTests
{
    // Priced, but not known to take tools.
    private static readonly string[] WithoutTools = ["chat-latest", "gpt-6.2-cyber", "gpt-6-cyber"];

    [TestCase("gpt-6.3-astra", 8.00, 40.00)]
    [TestCase("gpt-6.2-sol", 2.00, 10.00)]
    [TestCase("gpt-6-astra", 10.00, 50.00)]
    [TestCase("gpt-6-luna", 0.10, 0.50)]
    [TestCase("gpt-5.6-terra", 2.00, 12.00)]
    [TestCase("gpt-5.5-pro-2026-04-23", 30.00, 180.00)]
    [TestCase("gpt-5.4", 2.50, 15.00)]
    [TestCase("gpt-5.4-mini", 0.75, 4.50)]
    [TestCase("gpt-5", 1.25, 10.00)]
    [TestCase("GPT-4o", 2.50, 10.00)]
    [TestCase("gpt-4o-mini-2024-07-18", 0.15, 0.60)]
    [TestCase("gpt-3.5-turbo-0125", 0.50, 1.50)]
    [TestCase("o3", 2.00, 8.00)]
    [TestCase("o3-pro", 20.00, 80.00)]
    [TestCase("ft:gpt-4o-mini-2024-07-18:org::id", 0.30, 1.20)]
    public async Task AResponse_IsCostedAtTheModelsPrices(string model, double inputPerMillion, double outputPerMillion)
    {
        var response = await MillionTokensAsync(model, azure: false);

        response.Cost.Should().Be(EfVersionSql.Decimal(inputPerMillion) + EfVersionSql.Decimal(outputPerMillion));
        response.PriceEstimated.Should().BeFalse();
    }

    [TestCase("gpt-7", false)]
    [TestCase("gpt-5.4-next", false)]
    [TestCase("gpt-4o-next-mini", false)]
    [TestCase("ft:gpt-6-luna:org::id", false)]
    [TestCase("ft:", false)]
    [TestCase("gpt-6.2-sol", true)]
    [TestCase("my-deployment", true)]
    public async Task AModelWithoutAPrice_IsCostedAtTheDefaultRate_AndMarked(string model, bool azure)
    {
        var response = await MillionTokensAsync(model, azure);

        response.Cost.Should().Be(20.00m);
        response.PriceEstimated.Should().BeTrue();
    }

    // The service counts reasoning inside the output tokens: it is paid for once, at the output price.
    [Test]
    public async Task ReasoningTokens_ArePaidForOnce_AsOutput()
    {
        const string body = """
            {"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}],
             "usage":{"input_tokens":1000000,"output_tokens":1000000,"output_tokens_details":{"reasoning_tokens":900000}}}
            """;

        var response = await CompleteAsync("gpt-5.5-pro", azure: false, body);

        response.Cost.Should().Be(210.00m, "1M input at 30 and 1M output, its reasoning included, at 180 per million");
    }

    [Test]
    public void EveryNameTheToolRulesKnow_HasAPrice()
    {
        foreach (var name in OpenAiTools.ReasoningModels)
        {
            OpenAiPrices.Models.Keys.Should().Contain(x => x.Split('-')[0] == name, $"{name} is known to OpenAiTools");
        }

        foreach (var flavor in OpenAiTools.Gpt6Flavors)
        {
            OpenAiPrices.Models.Keys.Should().Contain(x => x.StartsWith("gpt-6") && x.EndsWith("-" + flavor), $"GPT-6 {flavor} is known to OpenAiTools");
        }

        // GPT-3 is the oldest the chat APIs have served.
        string[] variants = ["", "-pro", "-codex", .. OpenAiTools.Gpt6Flavors.Select(x => "-" + x)];
        var generations = Enumerable.Range(3, 20)
            .Where(x => variants.Any(y => TakesTools($"gpt-{x}{y}")))
            .ToList();
        generations.Should().Contain([3, 4, 5, 6]);
        foreach (var generation in generations)
        {
            OpenAiPrices.Models.Keys.Should().Contain(x => x.StartsWith($"gpt-{generation}"), $"GPT-{generation} is known to OpenAiTools");
        }
    }

    // The models the documentation says take tools.
    [TestCase("gpt-3.5-turbo", "gpt-4", "gpt-4-turbo", "gpt-4.1", "gpt-4.1-mini", "gpt-4.1-nano", "gpt-4o", "gpt-4o-mini")]
    [TestCase("gpt-5", "gpt-5-mini", "gpt-5-nano", "gpt-5.1", "gpt-5.2", "gpt-5.4", "gpt-5.4-mini", "gpt-5.4-nano", "gpt-5.5")]
    [TestCase("gpt-5.6", "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna")]
    [TestCase("gpt-5-pro", "gpt-5.2-pro", "gpt-5.4-pro", "gpt-5.5-pro", "gpt-5-codex", "gpt-5.1-codex", "gpt-5.2-codex", "gpt-5.3-codex")]
    [TestCase("gpt-6-astra", "gpt-6-sol", "gpt-6-luna", "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6.2-astra", "gpt-6.2-sol", "gpt-6.3-astra")]
    [TestCase("o1", "o1-pro", "o3", "o3-mini", "o3-pro", "o4-mini")]
    public void AModelThatTakesTools_HasAPrice(params string[] models)
    {
        models.Should().OnlyContain(x => TakesTools(x) && OpenAiPrices.Of(x) != null);
    }

    [Test]
    public void AModelWithAPrice_IsKnownToTheToolRules()
    {
        OpenAiPrices.Models.Keys
            .Where(x => !TakesTools(x))
            .Should().BeEquivalentTo(WithoutTools, "a model added to the price table is judged by OpenAiTools too");
    }

    private static bool TakesTools(string model)
    {
        return OpenAiTools.ModeOf(model, isAzure: false) != OpenAiToolMode.None;
    }

    // An answer of a million input and a million output tokens, in the shape of the API the model answers on.
    private static Task<LlmResponse> MillionTokensAsync(string model, bool azure)
    {
        return CompleteAsync(
            model,
            azure,
            OpenAiTools.ModeOf(model, azure) == OpenAiToolMode.ResponsesOnly
                ? """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}],"usage":{"input_tokens":1000000,"output_tokens":1000000}}"""
                : """{"choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000000,"completion_tokens":1000000}}""");
    }

    private static async Task<LlmResponse> CompleteAsync(string model, bool azure, string body)
    {
        var client = new HttpClient(new OpenAiCompatibleProviderTests.StubHandler(_ => OpenAiCompatibleProviderTests.Json(HttpStatusCode.OK, body)));
        var provider = azure
            ? OpenAiCompatibleProvider.ForAzure(client, "https://h.example/", TestCredentials.ProviderSecretKey, model)
            : OpenAiCompatibleProvider.ForOpenAi(client, TestCredentials.ProviderSecretKey, model);

        return await provider.CompleteAsync(OpenAiCompatibleProviderTests.GoldenRequest());
    }
}
