using System.Security.Cryptography;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Services;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>An uploaded file as it waits in <see cref="ProjectDocumentUpload"/>: name, bytes and whether it may replace a document.</summary>
internal sealed record WaitingUpload(string FileName, byte[] File, bool Replace)
{
    private const string ReplaceFlag = "replace";

    /// <summary>
    /// The whole upload as one encrypted value. The file name has no line break (<c>PushSourceInput.Path</c>), so each part
    /// is a line. It is not part of the re-encryption run: a row lives for minutes, and a previous key still reads it.
    /// </summary>
    public string Protect(IEncryptionService encryption)
    {
        // Written in place: the file as text is several times its size, so it is built once.
        var header = $"{(Replace ? ReplaceFlag : string.Empty)}\n{FileName}\n";
        var length = header.Length + ((File.Length + 2) / 3 * 4);
        var plain = string.Create(length, (Header: header, File), static (span, x) =>
        {
            x.Header.CopyTo(span);
            Convert.TryToBase64Chars(x.File, span[x.Header.Length..], out _);
        });

        return ProjectDocumentUpload.EncryptedPrefix + encryption.Encrypt(plain);
    }

    /// <summary>The upload <paramref name="payload"/> holds; null when it was cleared or cannot be decrypted.</summary>
    public static WaitingUpload? Read(string payload, IEncryptionService encryption)
    {
        if (!payload.StartsWith(ProjectDocumentUpload.EncryptedPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var parts = encryption.Decrypt(payload[ProjectDocumentUpload.EncryptedPrefix.Length..]).Split('\n', 3);

            return parts.Length == 3
                ? new WaitingUpload(parts[1], Convert.FromBase64String(parts[2]), parts[0] == ReplaceFlag)
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public override string ToString() => $"{nameof(WaitingUpload)} {{ {RedactedPrint.Mask} }}";
}
