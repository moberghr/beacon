using Microsoft.Extensions.Options;
using Beacon.AI.Services.Documentation;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Configuration;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;

namespace Beacon.AI.Services.Mcp;

/// <summary>
/// Answers a knowledge question from the project's stored documentation, schema and search results. Stored documentation
/// of the sections that can list values discovered in the data (<see cref="ProjectDocSectionTypes.ListingValues"/>) is row
/// data — as the export, as chunks and as search results cut from it, a chunk or result whose section type cannot be told
/// included (<see cref="DocChunkHit.MayListValues"/>, <see cref="SearchResult.MayListValues"/>): a prompt that carries it is logged by the row-data
/// egress log, and while row data may not reach the LLM provider (<c>Beacon:Mcp:ForbidRowDataToLlm</c>) those sections stay
/// out of the prompt.
/// </summary>
internal sealed class KnowledgeAnswerService(
    IKnowledgeGraphService knowledgeGraph,
    IProjectDocumentationService documentationService,
    ILlmRowDataEgress rowDataEgress,
    IOptions<McpDeploymentOptions> deploymentOptions) : IKnowledgeAnswerService
{
    private const int SearchResultCount = 10;
    private const int SearchRounds = 3;
    private const int SearchWindowGrowth = 4;

    public async Task<string> AnswerAsync(
        ILlmProvider llmProvider,
        int projectId,
        string question,
        McpSettingsData settings,
        CancellationToken ct)
    {
        var forbidRowData = deploymentOptions.Value.ForbidRowDataToLlm;
        var projectContextTask = knowledgeGraph.GetProjectContextForLlmAsync(projectId, ct);
        // The answer is written from tables, generated documentation and glossary as well, so ask only ever serves callers
        // of the whole project.
        var searchTask = SearchResultsAsync(projectId, question, forbidRowData, ct);
        // Under the lock the chunks that may list values are left out by the retrieval itself, so they do not use up the
        // limit; the filter below still decides what is sent.
        var docChunksTask = forbidRowData
            ? knowledgeGraph.GetRelevantDocChunksWithoutListedValuesAsync(projectId, question, DocumentAudienceScope.Project, settings.DocChunkTopK, ct)
            : knowledgeGraph.GetRelevantDocChunksAsync(projectId, question, DocumentAudienceScope.Project, settings.DocChunkTopK, ct);
        // Under the lock only the export that holds no value-listing section is read: a host's own service that does not
        // provide it gives no documentation.
        var docTask = forbidRowData
            ? documentationService.ExportLatestWithoutListedValuesAsync(projectId, ct)
            : documentationService.ExportLatestToMarkdownAsync(projectId, ct);

        await Task.WhenAll(projectContextTask, searchTask, docChunksTask, docTask);

        var projectContext = projectContextTask.Result;
        var searchResults = searchTask.Result
            .Where(x => !forbidRowData || !x.MayListValues)
            .ToList();
        var docChunks = docChunksTask.Result
            .Where(x => !forbidRowData || !x.MayListValues)
            .ToList();
        var documentation = docTask.Result;

        // A search result's snippet is the stored text of its section, so one cut from a value-listing section carries it.
        var sendsListedValues = searchResults.Any(x => x.MayListValues);

        var context = "";

        // Tier-3 ⑨: when doc-chunk embeddings exist for the project, build the documentation context from the
        // top-K masked-question-nearest chunks (situating blurb + chunk) instead of char-truncating the whole
        // documentation. Fall back to today's char-truncation when nothing is indexed / the embedder is off.
        if (docChunks.Count > 0)
        {
            sendsListedValues |= docChunks.Any(x => x.MayListValues);
            context += "## Project Documentation\n\n";
            foreach (var chunk in docChunks)
            {
                context += string.IsNullOrWhiteSpace(chunk.ContextualBlurb)
                    ? chunk.ChunkText
                    : chunk.ContextualBlurb + "\n\n" + chunk.ChunkText;
                context += "\n\n";
            }
        }
        else if (!string.IsNullOrEmpty(documentation))
        {
            // The whole documentation can hold sections that list values, so sending it is logged. The export read under the
            // lock holds only sections of the types known not to.
            sendsListedValues |= !forbidRowData;
            context += "## Project Documentation\n\n";
            context += documentation.Length > 6000 ? documentation[..6000] + "\n\n[... truncated ...]\n" : documentation;
            context += "\n\n";
        }

        if (!string.IsNullOrEmpty(projectContext))
        {
            context += "## Project Schema & Data Sources\n\n";
            context += projectContext + "\n\n";
        }

        if (searchResults.Count > 0)
        {
            context += "## Relevant Search Results\n\n";
            foreach (var result in searchResults)
            {
                context += $"- **{result.SchemaName}.{result.TableName}** ({result.DataSourceName})";
                if (!string.IsNullOrEmpty(result.Description))
                {
                    context += $": {result.Description}";
                }

                context += "\n";
            }

            context += "\n";
        }

        if (string.IsNullOrWhiteSpace(context))
        {
            return "No documentation or knowledge base available for this project. Generate project documentation first.";
        }

        var systemPrompt = $"""
            You are a knowledgeable assistant for a data project. Answer the user's question based on the provided project documentation, schema information, and knowledge base.

            Rules:
            - Answer based on the provided context only — do not make up information
            - Be clear and concise
            - Reference specific tables, schemas, or data sources when relevant
            - If the context doesn't contain enough information to fully answer, say what you do know and suggest what documentation or data the user might need
            - {PromptData.Rule}
            """;

        var userMessage = "";
        if (!string.IsNullOrWhiteSpace(settings.GlobalInstruction))
        {
            userMessage += $"INSTRUCTIONS:\n{settings.GlobalInstruction}\n\n";
        }

        // The documentation, schema and search results are one data block; the question cannot write its markers.
        userMessage += $"CONTEXT:\n{PromptData.Fence("project knowledge", context)}\n\nQUESTION: {PromptData.Neutralise(question)}";

        var request = new LlmRequest
        {
            SystemPrompt = systemPrompt,
            Messages = [new ChatMessage(ConversationRole.User, userMessage)],
            Temperature = 0.3m,
            MaxTokens = 2048,
            Operation = LlmOperations.AskKnowledgeAnswer
        };

        // Stored documentation that can list discovered values is row data: the request carrying it is logged.
        var provider = rowDataEgress.Track(
            llmProvider,
            new LlmRowDataScope(projectId, [], sendsListedValues ? [LlmRowDataCategories.StoredDocumentation] : []));
        var response = await provider.CompleteAsync(request, ct);

        var text = $"# {question}\n\n";
        text += response.Content;

        return text;
    }

    // The search results of the answer: the best SearchResultCount. Under the lock a result that may list values is not
    // sent, and one that is left out must not use up the limit: while results were left out and fewer than the limit
    // remain, the search is asked again for four times as many, at most SearchRounds times in all (10, 40, then 160
    // results), and not again once a wider search found nothing more. What is sent is decided by SearchResult.MayListValues
    // alone, here and again by the caller.
    private async Task<List<SearchResult>> SearchResultsAsync(int projectId, string question, bool forbidRowData, CancellationToken ct)
    {
        var window = SearchResultCount;
        var results = await knowledgeGraph.SearchProjectAsync(question, projectId, DocumentAudienceScope.Project, window, ct);
        if (!forbidRowData)
        {
            return results;
        }

        var usable = WithoutListedValues(results);
        for (var round = 1; round < SearchRounds && usable.Count < SearchResultCount && usable.Count < results.Count; round++)
        {
            window *= SearchWindowGrowth;
            var wider = await knowledgeGraph.SearchProjectAsync(question, projectId, DocumentAudienceScope.Project, window, ct);
            if (wider.Count <= results.Count)
            {
                break;
            }

            results = wider;
            usable = WithoutListedValues(results);
        }

        return usable;
    }

    private static List<SearchResult> WithoutListedValues(List<SearchResult> results)
    {
        return results
            .Where(x => !x.MayListValues)
            .Take(SearchResultCount)
            .ToList();
    }
}
