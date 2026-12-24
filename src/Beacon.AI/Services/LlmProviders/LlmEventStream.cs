using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// Reads the server-sent events of a streamed completion. One event is held at a time and never more than the given
/// number of bytes, so a response that sends no event end cannot fill the memory; the answer's text has its own bound
/// (<see cref="LlmStreamText"/>). The response must have been read with
/// <see cref="HttpCompletionOption.ResponseHeadersRead"/>.
/// </summary>
internal static class LlmEventStream
{
    public static async IAsyncEnumerable<string> ReadAsync(
        HttpContent content,
        long maxEventBytes,
        Func<Exception> tooLarge,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var body = await content.ReadAsStreamAsync(cancellationToken);
        await using var bounded = new BoundedStream(body, maxEventBytes, tooLarge);
        await foreach (var item in SseParser.Create(bounded).EnumerateAsync(cancellationToken))
        {
            yield return item.Data;
        }
    }

    // Fails a read once one event is longer than maxBytes. An event ends at a blank line, and is measured where its bytes
    // are: the parser reads ahead, so what it has delivered says nothing about whose bytes were read.
    private sealed class BoundedStream(Stream inner, long maxBytes, Func<Exception> tooLarge) : Stream
    {
        private long _eventBytes;
        private bool _lineIsEmpty = true;
        private bool _afterCarriageReturn;
        private bool _eventEnded;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            Measure(buffer.Span[..read]);

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // A line ends with CR LF, LF or CR. The count restarts at the first byte after an event, not at its blank line: the LF
        // of that line's CR LF is still the event's own.
        private void Measure(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                var endsCrLf = value == '\n' && _afterCarriageReturn;
                _afterCarriageReturn = value == '\r';
                if (_eventEnded && !endsCrLf)
                {
                    _eventBytes = 0;
                    _eventEnded = false;
                }

                _eventBytes++;
                if (_eventBytes > maxBytes)
                {
                    throw tooLarge();
                }

                if (endsCrLf)
                {
                    continue;
                }

                if (value is not ((byte)'\n' or (byte)'\r'))
                {
                    _lineIsEmpty = false;
                    continue;
                }

                _eventEnded = _lineIsEmpty;
                _lineIsEmpty = true;
            }
        }
    }
}
