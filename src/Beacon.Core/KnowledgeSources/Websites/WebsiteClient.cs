using System.Net;
using System.Net.Http.Headers;
using Beacon.Core.Http;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>What to ask of a site: how far apart its requests are kept, which redirects are followed, and how much is read.</summary>
internal sealed record WebsiteRequest(Uri Address, TimeSpan Interval, Func<Uri, bool> Follows)
{
    /// <summary>Whether the body of an answer of this media type is read; null reads any.</summary>
    public Func<string?, bool>? Reads { get; init; }

    /// <summary>Reads only this many bytes and drops the rest; null reads the whole answer, up to the client's cap.</summary>
    public int? KeepBytes { get; init; }

    public override string ToString() => nameof(WebsiteRequest);
}

/// <summary>
/// What a site answered at <see cref="Address"/>, the address the last redirect led to. <see cref="Body"/> is null when the
/// status is no success or the media type is not one the request reads. Its text form names the status only.
/// </summary>
internal sealed record WebsiteAnswer(Uri Address, HttpStatusCode Status, string? MediaType, string? Charset, byte[]? Body, DateTime? LastModifiedUtc)
{
    /// <summary>The values of its <c>X-Robots-Tag</c> headers.</summary>
    public IReadOnlyList<string> RobotsTags { get; init; } = [];

    public bool IsSuccess => (int)Status is >= 200 and <= 299;

    public override string ToString() => $"WebsiteAnswer {{ Status = {(int)Status} }}";
}

/// <summary>
/// Requests public pages through the <see cref="BeaconHttpClients.Website"/> client: GET only, without credentials or
/// cookies, one after another at the pace asked for (<see cref="WebsiteRequestPacer"/>), tried again on 429 and 503 after
/// the wait the site asks for. A redirect is followed only to an address <see cref="WebsiteAddress.Resolve"/> keeps on the
/// same host and the caller's rule accepts, at most <see cref="WebsiteClient.MaxRedirects"/> times. Any status is answered;
/// what is no answer throws <see cref="WebsiteRequestException"/>. Logs nothing.
/// </summary>
internal interface IWebsiteClient
{
    Task<WebsiteAnswer> GetAsync(WebsiteRequest request, CancellationToken cancellationToken);
}

internal sealed class WebsiteClient(
    IHttpClientFactory httpClientFactory,
    WebsiteRequestPacer pacer,
    TimeProvider timeProvider) : IWebsiteClient
{
    internal const int MaxRedirects = 5;

    internal const int MaxAttempts = 3;

    public async Task<WebsiteAnswer> GetAsync(WebsiteRequest request, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(BeaconHttpClients.Website);
        var address = request.Address;
        for (var redirects = 0; ; redirects++)
        {
            using var response = await SendAsync(client, address, request.Interval, cancellationToken);
            var isRedirect = response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
            if (!isRedirect || response.Headers.Location == null)
            {
                return await AnswerAsync(response, address, request, cancellationToken);
            }

            var next = WebsiteAddress.Resolve(address, response.Headers.Location.OriginalString);
            if (next == null || !request.Follows(next))
            {
                throw WebsiteRequestException.Moved();
            }

            if (redirects >= MaxRedirects)
            {
                throw WebsiteRequestException.Malformed();
            }

            address = next;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri address, TimeSpan interval, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await pacer.WaitAsync(address.IdnHost, interval, cancellationToken);
            var response = await SendOnceAsync(client, address, cancellationToken);
            if (attempt >= MaxAttempts
                || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                || ConfluenceClient.RetryDelay(response, attempt, timeProvider.GetUtcNow()) is not { } wait)
            {
                return response;
            }

            response.Dispose();
            await Task.Delay(wait, timeProvider, cancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> SendOnceAsync(HttpClient client, Uri address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(WebsiteRobots.ProductToken, "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xhtml+xml"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml", 0.9));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));

        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw ex.HttpRequestError is HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
                or HttpRequestError.ProxyTunnelError
                or HttpRequestError.HttpProtocolError
                or HttpRequestError.InvalidResponse
                or HttpRequestError.ResponseEnded
                    ? WebsiteRequestException.Unreachable()
                    : WebsiteRequestException.Unreadable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw WebsiteRequestException.TimedOut();
        }
    }

    private static async Task<WebsiteAnswer> AnswerAsync(HttpResponseMessage response, Uri address, WebsiteRequest request, CancellationToken cancellationToken)
    {
        var type = response.Content.Headers.ContentType;
        var mediaType = type?.MediaType?.ToLowerInvariant();
        var isRead = response.IsSuccessStatusCode && request.Reads?.Invoke(mediaType) != false;
        if (isRead && response.Content.Headers.ContentEncoding.Any(x => !x.Equals("identity", StringComparison.OrdinalIgnoreCase)))
        {
            // Beacon asks for no compression and unpacks none: a small answer could unpack into a very large one.
            throw WebsiteRequestException.Unreadable();
        }

        var body = isRead
            ? await ReadAsync(response.Content, request.KeepBytes, cancellationToken)
            : null;

        return new WebsiteAnswer(address, response.StatusCode, mediaType, type?.CharSet?.Trim('"', '\'', ' '), body, response.Content.Headers.LastModified?.UtcDateTime)
        {
            RobotsTags = response.Headers.TryGetValues("X-Robots-Tag", out var tags) ? tags.ToList() : []
        };
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, int? keepBytes, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellationToken);
            using var body = new MemoryStream();
            if (keepBytes == null)
            {
                await stream.CopyToAsync(body, cancellationToken);

                return body.ToArray();
            }

            var buffer = new byte[8192];
            while (body.Length < keepBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, keepBytes.Value - body.Length)), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                body.Write(buffer, 0, read);
            }

            return body.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw WebsiteRequestException.Unreadable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw WebsiteRequestException.TimedOut();
        }
    }
}
