using System.Text;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// The text an answer has sent so far, held to <paramref name="maxBytes"/> of UTF-8: a delta that passes it fails
/// the answer with <paramref name="tooLarge"/>.
/// </summary>
public sealed class LlmStreamText(long maxBytes, Func<Exception> tooLarge)
{
    private readonly StringBuilder _text = new();
    private long _bytes;

    public int Length => _text.Length;

    /// <summary>The bytes left under the bound.</summary>
    public long Remaining => maxBytes - _bytes;

    public void Append(string delta)
    {
        Count(delta);
        _text.Append(delta);
    }

    /// <summary>Counts what the answer sends beside its text (a tool call's arguments) against the same bound.</summary>
    public void Count(string part)
    {
        Count(Encoding.UTF8.GetByteCount(part));
    }

    /// <summary>Counts <paramref name="bytes"/> the answer makes Beacon hold beside its text.</summary>
    public void Count(long bytes)
    {
        _bytes += bytes;
        if (_bytes > maxBytes)
        {
            throw tooLarge();
        }
    }

    public override string ToString()
    {
        return _text.ToString();
    }
}
