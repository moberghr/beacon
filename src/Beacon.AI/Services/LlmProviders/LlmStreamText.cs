using System.Text;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// The text a streamed answer has sent so far, held to <paramref name="maxBytes"/> of UTF-8: a delta that passes it fails
/// the stream with <paramref name="tooLarge"/>.
/// </summary>
public sealed class LlmStreamText(long maxBytes, Func<Exception> tooLarge)
{
    private readonly StringBuilder _text = new();
    private long _bytes;

    public int Length => _text.Length;

    public void Append(string delta)
    {
        _bytes += Encoding.UTF8.GetByteCount(delta);
        if (_bytes > maxBytes)
        {
            throw tooLarge();
        }

        _text.Append(delta);
    }

    public override string ToString()
    {
        return _text.ToString();
    }
}
