using System.Collections.Concurrent;
using System.Diagnostics;
using Beacon.Api.Telemetry;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Beacon.Tests.Unit;

/// <summary>A pushed document's path is text the caller wrote: a host's HTTP tracing leaves those requests out (§1.11).</summary>
[TestFixture]
public class PushedDocumentRequestsTests
{
    [TestCase("/beacon/api/projects/5/documents/crm/people/jane.md", true)]
    [TestCase("/BEACON/API/Projects/5/Documents/crm/x.md", true)]
    [TestCase("/beacon/api/projects/not-a-number/documents/crm/x.md", true)]
    [TestCase("/beacon/api/projects/5/documents", false)]
    [TestCase("/beacon/api/projects/5/imported-documents/7", false)]
    [TestCase("/beacon/api/projects/5", false)]
    [TestCase("/beacon/api/projects", false)]
    [TestCase("/other/projects/5/documents/crm/x.md", false)]
    public void IsPushedDocumentRequest_IsJudgedByThePath(string path, bool expected)
    {
        var request = new DefaultHttpContext().Request;
        request.Path = path;

        PushedDocumentRequests.IsPushedDocumentRequest(request).Should().Be(expected);
    }

    [Test]
    public async Task ATracingFilterWithIt_ExportsNoSpanOfADocumentRequest_AndKeepsTheOthers()
    {
        var spans = new SpanCollector();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddOpenTelemetry()
            .WithTracing(x => x
                .SetSampler(new AlwaysOnSampler())
                .AddAspNetCoreInstrumentation(y => y.Filter = z => !PushedDocumentRequests.IsPushedDocumentRequest(z.Request))
                .AddProcessor(spans));
        await using var app = builder.Build();
        app.MapMethods("/beacon/api/projects/{projectId:int}/documents/{sourceKey}/{**path}", ["PUT", "DELETE"], () => Results.NoContent());
        app.MapGet("/beacon/api/projects/{projectId:int}", () => Results.NoContent());
        await app.StartAsync();
        using var client = app.GetTestClient();

        (await client.PutAsync("/beacon/api/projects/5/documents/crm/jane-doe.md", null)).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/beacon/api/projects/5/documents/crm/jane-doe.md")).EnsureSuccessStatusCode();
        (await client.GetAsync("/beacon/api/projects/5")).EnsureSuccessStatusCode();

        // A span ends just after its response reached the client: the last request's arrives last.
        SpinWait.SpinUntil(() => spans.Paths.Contains("/beacon/api/projects/5"), TimeSpan.FromSeconds(10));
        spans.Paths.Should().Equal("/beacon/api/projects/5");
    }

    // Sees what an exporter would: the recorded spans of this test's own provider.
    private sealed class SpanCollector : BaseProcessor<Activity>
    {
        private readonly ConcurrentQueue<string?> _paths = new();

        public IReadOnlyList<string?> Paths => [.. _paths];

        public override void OnEnd(Activity data)
        {
            if (data.Recorded && data.GetTagItem("url.path") is string path && path.StartsWith("/beacon/api/projects/", StringComparison.Ordinal))
            {
                _paths.Enqueue(path);
            }
        }
    }
}
