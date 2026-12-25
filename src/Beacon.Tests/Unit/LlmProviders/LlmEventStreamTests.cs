using System.Text;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Exceptions;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// The size bound of a streamed response's events: each event is measured on its own, however the bytes arrive and
/// however far the parser reads ahead.
/// </summary>
[TestFixture]
public class LlmEventStreamTests
{
    private const int MaxEventBytes = 2000;

    [TestCase("\n")]
    [TestCase("\r\n")]
    [TestCase("\r")]
    public async Task EventsWithinTheBound_AreDelivered_WhenTheyArriveInOneRead(string newLine)
    {
        var (sizes, refused) = await ReadAsync(maxEventBytes: 1000, Event(600, newLine) + Event(600, newLine) + Event(600, newLine));

        sizes.Should().Equal(600, 600, 600);
        refused.Should().BeFalse();
    }

    // The parser reads 1,024 bytes at first: most of them belong to the second event.
    [TestCase("\n")]
    [TestCase("\r\n")]
    [TestCase("\r")]
    public async Task AnEventOverTheBound_IsRefused_WhenItsStartWasReadWithTheEventBefore(string newLine)
    {
        var (sizes, refused) = await ReadAsync(MaxEventBytes, Event(100, newLine) + Event(MaxEventBytes + 1, newLine));

        sizes.Should().Equal(100);
        refused.Should().BeTrue();
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    [TestCase("\r")]
    public async Task AnEventOfManyLines_IsMeasuredWhole(string newLine)
    {
        var lines = string.Concat(Enumerable.Repeat("data: " + new string('x', 94) + newLine, 25));

        var (sizes, refused) = await ReadAsync(MaxEventBytes, lines + newLine);

        sizes.Should().BeEmpty();
        refused.Should().BeTrue();
    }

    // Every byte counts, the line ends too: 125 lines of 8 bytes and a blank line of 2.
    [TestCase(1000, true)]
    [TestCase(1001, true)]
    [TestCase(1002, false)]
    public async Task BothBytesOfACrLf_AreCounted(int maxEventBytes, bool expectRefused)
    {
        var lines = string.Concat(Enumerable.Repeat("data:x\r\n", 125)) + "\r\n";
        lines.Length.Should().Be(1002);

        var (sizes, refused) = await ReadAsync(maxEventBytes, lines + lines);

        refused.Should().Be(expectRefused);
        sizes.Should().HaveCount(expectRefused ? 0 : 2);
    }

    // Keep-alive comments deliver no event, and each ends with a blank line of its own.
    [Test]
    public async Task KeepAliveComments_AreNotCountedTogether()
    {
        var comments = string.Concat(Enumerable.Repeat(": keep-alive\n\n", 500));

        var (sizes, refused) = await ReadAsync(MaxEventBytes, comments + Event(100, "\n"));

        sizes.Should().Equal(100);
        refused.Should().BeFalse();
    }

    private static string Event(int dataLength, string newLine)
    {
        return "data: " + new string('x', dataLength) + newLine + newLine;
    }

    private static async Task<(List<int> Sizes, bool Refused)> ReadAsync(int maxEventBytes, string body)
    {
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        var sizes = new List<int>();
        try
        {
            await foreach (var data in LlmEventStream.ReadAsync(content, maxEventBytes, () => new AiServiceException("too large"), CancellationToken.None))
            {
                sizes.Add(data.Length);
            }
        }
        catch (AiServiceException)
        {
            return (sizes, true);
        }

        return (sizes, false);
    }
}
