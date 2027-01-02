using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Data.Entities;

namespace Beacon.Core.Services;

/// <summary>
/// What every stored vector has to carry to be searched: the model's name, the version of the embedded text and the
/// fingerprint of the model that is running. A row of another one counts as not yet indexed and is made again.
/// </summary>
internal static class CurrentEmbedding
{
    public const string Model = "bge-small-en-v1.5";

    public const int Version = 1;

    /// <summary>
    /// The fingerprint as rows store it: one length whatever the embedding service reports, and empty for a service that
    /// reports none, as on the rows written before fingerprints were stored.
    /// </summary>
    public static string StoredFingerprint(string? modelFingerprint)
    {
        return string.IsNullOrEmpty(modelFingerprint)
            ? string.Empty
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(modelFingerprint)));
    }

    public static IQueryable<McpEmbedding> WhereCurrent(this IQueryable<McpEmbedding> embeddings, string storedFingerprint)
    {
        return embeddings
            .Where(x => x.Model == Model)
            .Where(x => x.EmbeddingVersion == Version)
            .Where(x => x.ModelFingerprint == storedFingerprint);
    }

    public static bool IsCurrent(McpEmbedding row, string storedFingerprint)
    {
        return IsCurrent(row.Model, row.EmbeddingVersion, row.ModelFingerprint, storedFingerprint);
    }

    public static bool IsCurrent(string model, int version, string rowFingerprint, string storedFingerprint)
    {
        return model == Model && version == Version && rowFingerprint == storedFingerprint;
    }
}
