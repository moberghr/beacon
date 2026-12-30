using System.Net;
using System.Text;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>
/// A website in memory, behind the client a website source uses: answers each path as a test sets it (404 otherwise) and
/// records every request as sent. No robots.txt unless a test sets one.
/// </summary>
internal sealed class FakeSite : HttpMessageHandler, IHttpClientFactory
{
    public const string Origin = "https://docs.example.com";

    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>The paths and queries requested, robots.txt left out.</summary>
    public IReadOnlyList<string> Paths => Requests
        .Select(x => x.RequestUri!.PathAndQuery)
        .Where(x => x != "/robots.txt")
        .ToList();

    public Action<string>? OnRequest { get; set; }

    public HttpClient CreateClient(string name) => new(this, false);

    public FakeSite Page(string path, string body)
        => Answer(path, () => Html($"<html><head><title>{path}</title></head><body><main>{body}</main></body></html>"));

    public FakeSite Robots(string text) => Answer("/robots.txt", () => Text(text, "text/plain"));

    public FakeSite Sitemap(string path, params string[] addresses)
    {
        var entries = string.Concat(addresses.Select(x => $"<url><loc>{x}</loc></url>"));

        return Answer(path, () => Text($"<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">{entries}</urlset>", "application/xml"));
    }

    public FakeSite Status(string path, HttpStatusCode status) => Answer(path, () => new HttpResponseMessage(status));

    public FakeSite Redirect(string path, string location)
        => Answer(path, () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            response.Headers.TryAddWithoutValidation("Location", location);

            return response;
        });

    public FakeSite Fail(string path, Exception exception) => Answer(path, () => throw exception);

    public FakeSite Answer(string path, Func<HttpResponseMessage> answer)
    {
        _answers[path] = answer;

        return this;
    }

    public static HttpResponseMessage Html(string body) => Text(body, "text/html");

    public static HttpResponseMessage Text(string body, string mediaType)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var path = request.RequestUri!.PathAndQuery;
        OnRequest?.Invoke(path);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(_answers.TryGetValue(path, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
