using System.Globalization;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Beacon.Api.Endpoints;

/// <summary>
/// The multipart form of an upload. The route reads it itself, never as a parameter: ASP.NET Core reads a bound form whole
/// before the endpoint filters run (rate limit, permission, antiforgery), so refused requests would hold their files too.
/// The body is read only once the request has one of <see cref="MaxConcurrentUploads"/> slots of this process
/// (<see cref="TakeSlot"/>), which the route holds until it answers; without a free slot the upload is refused (429) unread.
/// A body that is not in after <see cref="ReadTimeout"/> is given up, whatever the host's own request timeout, so that a slow
/// sender gives its slot back; ASP.NET Core then closes the connection.
/// </summary>
internal sealed record DocumentUploadForm(IFormFile File, bool? Replace = null, DocumentAudience? ExpectedAudience = null)
{
    internal const int MaxConcurrentUploads = 4;

    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(5);

    internal const string BusyMessage = "Too many files are being uploaded right now; try again in a moment.";

    internal const string NoFileMessage = "Send one file, in the form field \"file\".";

    internal const string AudienceMessage = "The form field \"expectedAudience\" is the number of an audience.";

    internal const string ReplaceMessage = "The form field \"replace\" is either true or false.";

    private static readonly SemaphoreSlim Slots = new(MaxConcurrentUploads, MaxConcurrentUploads);

    /// <summary>A slot to read one upload with, freed when it is disposed.</summary>
    public static IDisposable TakeSlot()
    {
        return Slots.Wait(0, CancellationToken.None) ? new Slot() : throw new BeaconRateLimitedException(BusyMessage);
    }

    /// <summary>The form, or null with the status to answer when the body is no form or over its limit.</summary>
    public static async Task<(DocumentUploadForm? Form, int Refused)> ReadAsync(HttpRequest request, int maxBodyBytes, CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
        {
            return (null, StatusCodes.Status415UnsupportedMediaType);
        }

        using var timeout = new CancellationTokenSource(ReadTimeout, request.HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            // Kept in memory whole: the framework would write a larger body to a temporary file, unencrypted.
            var form = await request.ReadFormAsync(
                new FormOptions
                {
                    MemoryBufferThreshold = maxBodyBytes,
                    MultipartBodyLengthLimit = maxBodyBytes,
                    ValueCountLimit = 8
                },
                bounded.Token);
            var file = form.Files.GetFile("file") ?? throw new BeaconValidationException(NoFileMessage);

            return (new DocumentUploadForm(file, ReplaceOf(form["replace"]), AudienceOf(form["expectedAudience"])), 0);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return (null, StatusCodes.Status408RequestTimeout);
        }
        catch (BadHttpRequestException ex)
        {
            return (null, ex.StatusCode);
        }
        catch (InvalidDataException)
        {
            return (null, StatusCodes.Status400BadRequest);
        }
    }

    public async Task<byte[]> BytesAsync(CancellationToken cancellationToken)
    {
        var bytes = new byte[File.Length];
        await using var stream = File.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);

        return bytes;
    }

    private static bool? ReplaceOf(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return bool.TryParse(value, out var replace) ? replace : throw new BeaconValidationException(ReplaceMessage);
    }

    // Whether it is an audience Beacon knows is the command's to say.
    private static DocumentAudience? AudienceOf(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var audience)
            ? (DocumentAudience)audience
            : throw new BeaconValidationException(AudienceMessage);
    }

    private sealed class Slot : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                Slots.Release();
            }
        }
    }
}
