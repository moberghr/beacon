using Beacon.Core.Data.Enums;

namespace Beacon.Core.HostDocs;

/// <summary>
/// The audience one retrieval call serves, and the document audiences that call may return. Every read of imported
/// documents or their chunks states one: it is part of the search itself
/// (<see cref="ImportedDocumentServing"/>), never applied to its results.
/// </summary>
public sealed class DocumentAudienceScope
{
    private DocumentAudienceScope(DocumentAudience audience, params DocumentAudience[] served)
    {
        Audience = audience;
        Served = Array.AsReadOnly(served);
    }

    /// <summary>A caller who can read the project: every document, whatever its audience.</summary>
    public static DocumentAudienceScope Project { get; } =
        new(DocumentAudience.Project, DocumentAudience.Project, DocumentAudience.SignedIn, DocumentAudience.Public);

    /// <summary>A signed-in user of the documented product: documents for signed-in users and public ones.</summary>
    public static DocumentAudienceScope SignedIn { get; } =
        new(DocumentAudience.SignedIn, DocumentAudience.SignedIn, DocumentAudience.Public);

    /// <summary>Anyone: public documents only.</summary>
    public static DocumentAudienceScope Public { get; } =
        new(DocumentAudience.Public, DocumentAudience.Public);

    /// <summary>The audience the call serves.</summary>
    public DocumentAudience Audience { get; }

    /// <summary>The audiences of the documents the call may return. A stored value that is not defined is in none of them.</summary>
    public IReadOnlyList<DocumentAudience> Served { get; }

    /// <summary>
    /// The call may return imported documents and nothing else: no generated documentation, tables, columns, glossary
    /// or examples. True for every audience narrower than the project.
    /// </summary>
    public bool DocumentsOnly => Audience != DocumentAudience.Project;

    /// <summary>
    /// Whether a caller whose highest audience is this one may ask for <paramref name="requested"/>: the same audience or a
    /// narrower one. Decided by the served set, not by comparing the enum's numbers, where a higher value is narrower.
    /// </summary>
    public bool Allows(DocumentAudience requested) => Served.Contains(requested);

    /// <summary>The scope that serves <paramref name="audience"/>; a value that is not defined gets the narrowest, <see cref="Public"/>.</summary>
    public static DocumentAudienceScope Of(DocumentAudience audience)
    {
        return audience switch
        {
            DocumentAudience.Project => Project,
            DocumentAudience.SignedIn => SignedIn,
            _ => Public
        };
    }
}
