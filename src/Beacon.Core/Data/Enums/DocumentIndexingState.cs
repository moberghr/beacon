namespace Beacon.Core.Data.Enums;

/// <summary>How search finds an imported document. Its text is found by keyword in every state.</summary>
public enum DocumentIndexingState
{
    /// <summary>By keyword only: the host has no embedder, or semantic retrieval is off for the project.</summary>
    KeywordOnly = 0,

    /// <summary>By keyword only until its embeddings are made, by a background job or the recurring re-index.</summary>
    Pending = 1,

    /// <summary>By keyword and by meaning: every part of its current text is embedded.</summary>
    Indexed = 2
}
