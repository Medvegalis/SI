using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SImulator.ViewModel.ButtonManagers.Esp;

/// <summary>
/// Lightweight diagnostics for the ESP serial bridge.
/// Every line is handed to a background writer thread which mirrors it to
/// <see cref="Debug.WriteLine(string)"/> (debugger / DebugView) and appends it to a text file,
/// so the raw COM traffic is inspectable without a debugger.
/// Writing never blocks the caller and never throws: <see cref="Debug.WriteLine(string)"/> and
/// file I/O are far too slow to be done on the serial receive path, where a few hundred
/// milliseconds of extra latency is exactly what makes a button press feel late.
/// </summary>
public static class EspLog
{
    /// <summary>Maximum number of lines awaiting the writer before new ones are dropped.</summary>
    private const int MaxQueuedLines = 4096;

    private const int WriterIdleWaitMs = 250;

    private static readonly ConcurrentQueue<string> _pending = new();
    private static readonly AutoResetEvent _signal = new(false);
    private static readonly object _writerGate = new();

    private static Thread? _writer;
    private static int _queued;
    private static int _dropped;

    /// <summary>
    /// Full path of the log file. Logged once at startup so it is easy to find.
    /// </summary>
    public static string FilePath { get; } = Path.Combine(Path.GetTempPath(), "si-esp.log");

    /// <summary>
    /// True when <see cref="Write"/> should also mirror to the console/debugger.
    /// </summary>
    public static bool ToDebug { get; set; } = true;

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [T{Environment.CurrentManagedThreadId:D2}] {message}";

        // Hand the line over and return: the caller may be the serial reader or the UI thread.
        if (Interlocked.Increment(ref _queued) > MaxQueuedLines)
        {
            Interlocked.Decrement(ref _queued);
            Interlocked.Increment(ref _dropped);
            return;
        }

        _pending.Enqueue(line);
        _signal.Set();
        EnsureWriter();
    }

    /// <summary>
    /// Renders a byte span as hex + printable ASCII for wire-level inspection.
    /// </summary>
    public static string Hex(ReadOnlySpan<byte> data)
    {
        var hex = new StringBuilder(data.Length * 3);
        var ascii = new StringBuilder(data.Length);

        foreach (var b in data)
        {
            hex.Append(b.ToString("X2")).Append(' ');
            ascii.Append(b is >= 32 and < 127 ? (char)b : '.');
        }

        return $"{data.Length} bytes | {hex}| {ascii}";
    }

    private static void EnsureWriter()
    {
        if (_writer != null)
        {
            return;
        }

        lock (_writerGate)
        {
            if (_writer != null)
            {
                return;
            }

            // A dedicated background thread: not a ThreadPool thread, which the serial reader
            // and the IOCP completion callbacks depend on.
            var writer = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "ESP log writer",
            };

            _writer = writer;
            writer.Start();
        }
    }

    private static void WriterLoop()
    {
        var lines = new List<string>(64);
        var batch = new StringBuilder(4096);
        StreamWriter? file = null;

        while (true)
        {
            try
            {
                _signal.WaitOne(WriterIdleWaitMs);

                lines.Clear();
                while (_pending.TryDequeue(out var line))
                {
                    Interlocked.Decrement(ref _queued);
                    lines.Add(line);
                }

                var dropped = Interlocked.Exchange(ref _dropped, 0);

                if (dropped > 0)
                {
                    lines.Add($"{DateTime.Now:HH:mm:ss.fff} --- {dropped} log line(s) dropped (writer too slow) ---");
                }

                if (lines.Count == 0)
                {
                    continue;
                }

                batch.Clear();

                foreach (var line in lines)
                {
                    if (ToDebug)
                    {
                        Debug.WriteLine($"ESP {line}");
                    }

                    batch.Append(line).Append(Environment.NewLine);
                }

                file ??= OpenFile();

                if (file != null)
                {
                    file.Write(batch);

                    // Keep the file readable while the game runs (it is tailed during diagnosis).
                    if (_pending.IsEmpty)
                    {
                        file.Flush();
                    }
                }
            }
            catch (Exception exc)
            {
                // Diagnostics must never break the game - but say so once per failure.
                lines.Clear();
                ReleaseAll();

                if (file != null)
                {
                    try
                    {
                        file.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }

                    file = null;
                }

                Debug.WriteLine($"ESP log writer error: {exc}");
            }
        }
    }

    private static StreamWriter? OpenFile()
    {
        try
        {
            var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Write);
            return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            return null;
        }
    }

    private static void ReleaseAll()
    {
        while (_pending.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _queued);
        }
    }
}
