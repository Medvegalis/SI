using System.Text;

namespace SImulator.ViewModel.ButtonManagers.Esp;

/// <summary>
/// Accumulates raw serial bytes and extracts complete newline-terminated frames.
/// Handles both fragmented and coalesced frames. This class is not thread-safe;
/// the caller must serialize access.
/// </summary>
public sealed class EspSerialFramer
{
    private readonly List<byte> _buffer = new();
    private readonly Encoding _encoding;

    public EspSerialFramer(Encoding? encoding = null) => _encoding = encoding ?? Encoding.UTF8;

    /// <summary>
    /// Appends received bytes and returns any frames completed by this push.
    /// A frame is a sequence of bytes terminated by a newline (<c>\n</c>).
    /// </summary>
    public IReadOnlyList<string> Push(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            _buffer.Add(b);
        }

        var frames = new List<string>();
        var start = 0;

        for (var i = 0; i < _buffer.Count; i++)
        {
            if (_buffer[i] != (byte)'\n')
            {
                continue;
            }

            var frame = _encoding.GetString(_buffer.GetRange(start, i - start).ToArray()).Trim('\r', '\n', ' ', '\t');

            if (frame.Length > 0)
            {
                frames.Add(frame);
            }

            start = i + 1;
        }

        if (start > 0)
        {
            _buffer.RemoveRange(0, start);
        }

        return frames;
    }
}
