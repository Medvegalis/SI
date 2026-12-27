using SImulator.ViewModel;
using SImulator.ViewModel.ButtonManagers;
using SImulator.ViewModel.ButtonManagers.Esp;
using SImulator.ViewModel.Contracts;
using SImulator.ViewModel.Core;
using System.IO.Ports;
using System.Text;
using System.Text.Json;
using Utils;

namespace SImulator.Implementation.ButtonManagers;

/// <summary>
/// Provides ESP32-based player buttons over a serial port.
/// The PC is authoritative: the ESP bridge only requests presses and displays state.
/// </summary>
/// <remarks>
/// Receiving is done by a dedicated thread rather than by <see cref="SerialPort.DataReceived"/>.
/// <see cref="SerialPort.Read(int)"/> is a <c>BeginRead</c>/<c>EndRead</c> pair: it hands an overlapped
/// read to the driver and then blocks on a wait handle that is only signalled once a ThreadPool
/// thread runs the I/O completion callback. Reading inside the <c>DataReceived</c> handler - which
/// itself runs on a ThreadPool thread - therefore makes every read wait for one more pool thread,
/// and when the pool has to grow that wait is ~0.5-1 s. That is long enough to be perceived as a
/// late button press, so no serial I/O is allowed to touch a ThreadPool thread here:
/// <c>DataReceived</c> only wakes the reader thread, which does the reading.
/// </remarks>
public sealed class CustomEspButtonHook : ButtonManagerBase, ICommandExecutor
{
    private const int BaudRate = 115200;
    private const int ReadTimeoutMs = 500;
    private const int WriteTimeoutMs = 500;
    private const int StateDebounceMs = 50;
    private const int ReadBufferSize = 8192;

    private readonly string _portName;
    private readonly SerialPort _comPort = new();
    private readonly EspSerialFramer _framer = new();
    private readonly EspPressDeduplicator _pressDeduplicator = new();

    // Serializes outbound writes so message order is retained.
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    // Signals the reader thread that the port has bytes. Set from the DataReceived event, which
    // is only used as a wake-up: no work (and no serial I/O) happens on its ThreadPool thread.
    private readonly AutoResetEvent _dataArrived = new(false);

    // Touched only by the reader thread.
    private readonly byte[] _readBuffer = new byte[ReadBufferSize];

    private Thread? _readerThread;
    private volatile bool _readerStop;

    private CancellationTokenSource? _sendCancellation;
    private int _sequence;

    // Accessed only on the UI thread.
    private bool _canPress;

    public CustomEspButtonHook(string portName, IButtonManagerListener buttonManagerListener) : base(buttonManagerListener)
    {
        EspLog.Write($"=== CustomEspButtonHook ctor: instance {GetHashCode()}, port '{portName}', log file {EspLog.FilePath}");

        _portName = portName;

        // Subscribe once; Start()/Stop() must not add or remove the handler.
        _comPort.DataReceived += ComPort_DataReceived;
    }

    public override bool Start()
    {
        EspLog.Write($"Start(): requested, port='{_portName}', alreadyOpen={_comPort.IsOpen}, available=[{string.Join(", ", SerialPort.GetPortNames())}]");

        if (_comPort.IsOpen)
        {
            EspLog.Write("Start(): port already open, nothing to do");
            return true;
        }

        try
        {
            ConfigurePort();
            _comPort.Open();
            StartReaderThread();
            EspLog.Write($"Start(): OPENED {_comPort.PortName} @ {_comPort.BaudRate} 8N1 (Dtr={_comPort.DtrEnable}, Rts={_comPort.RtsEnable})");
            return true;
        }
        catch (Exception exc)
        {
            EspLog.Write($"Start(): FAILED to open '{_portName}': {exc.GetType().Name}: {exc.Message}");
            ShowError(exc.ToString());
            return false;
        }
    }

    public override void Stop()
    {
        EspLog.Write($"Stop(): port open={_comPort.IsOpen}");

        StopReaderThread();

        try
        {
            if (_comPort.IsOpen)
            {
                _comPort.Close();
            }
        }
        catch (Exception exc)
        {
            EspLog.Write($"ESP stop error: {exc}");
        }
    }

    public override ValueTask DisposeAsync()
    {
        EspLog.Write($"DisposeAsync(): instance {GetHashCode()}");

        _comPort.DataReceived -= ComPort_DataReceived;

        _sendCancellation?.Cancel();
        _sendCancellation?.Dispose();
        _sendCancellation = null;

        StopReaderThread();

        try
        {
            if (_comPort.IsOpen)
            {
                _comPort.Close();
            }

            _comPort.Dispose();
        }
        catch (Exception exc)
        {
            EspLog.Write($"ESP dispose error: {exc}");
        }

        _dataArrived.Dispose();

        return ValueTask.CompletedTask;
    }

    public override ICommandExecutor? TryGetCommandExecutor() => this;

    public override void OnPlayersChanged() => UI.Execute(
        ScheduleStateSend,
        exc => EspLog.Write($"ESP OnPlayersChanged error: {exc}"));

    public void SetButtonsEnabled(bool canPress) => UI.Execute(
        () =>
        {
            EspLog.Write($"SetButtonsEnabled(canPress={canPress})");
            _canPress = canPress;
            ScheduleStateSend();
        },
        exc => EspLog.Write($"ESP SetButtonsEnabled error: {exc}"));

    private void ConfigurePort()
    {
        EspLog.Write($"ConfigurePort(): {_portName} @ {BaudRate} 8N1");
        _comPort.PortName = _portName;
        _comPort.BaudRate = BaudRate;
        _comPort.Parity = Parity.None;
        _comPort.DataBits = 8;
        _comPort.StopBits = StopBits.One;
        _comPort.Handshake = Handshake.None;
        // Assert DTR/RTS: native-USB-CDC ESP32 boards (S2/S3/C3) gate their TX on the
        // host's DTR line (TinyUSB tud_cdc_connected()); with DTR low the device discards
        // everything it prints, which looks like "PC->ESP works, ESP->PC is dead".
        _comPort.DtrEnable = true;
        _comPort.RtsEnable = true;
        _comPort.ReadTimeout = ReadTimeoutMs;
        _comPort.WriteTimeout = WriteTimeoutMs;
    }

    private void StartReaderThread()
    {
        _readerStop = false;

        var reader = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "ESP serial reader",
        };

        _readerThread = reader;
        reader.Start();
    }

    private void StopReaderThread()
    {
        _readerStop = true;
        _dataArrived.Set();

        var reader = _readerThread;
        _readerThread = null;

        if (reader == null)
        {
            return;
        }

        // The loop is between two waits, so it notices the flag immediately; the timeout only
        // guards against a read that is already in flight.
        if (!reader.Join(ReadTimeoutMs + 500))
        {
            EspLog.Write("StopReaderThread(): reader thread did not stop in time");
        }
    }

    /// <summary>
    /// Wakes the reader thread. Runs on a ThreadPool thread, so it must not read the port:
    /// the blocking read belongs to <see cref="ReadLoop"/> (see the type remarks).
    /// </summary>
    private void ComPort_DataReceived(object sender, SerialDataReceivedEventArgs e) => _dataArrived.Set();

    /// <summary>
    /// Receives frames on a dedicated thread. Blocking here costs nothing but one thread;
    /// doing it on a ThreadPool thread costs the whole receive path (see the type remarks).
    /// </summary>
    private void ReadLoop()
    {
        EspLog.Write($"ReadLoop(): started on thread {Environment.CurrentManagedThreadId}");

        while (!_readerStop)
        {
            try
            {
                // Woken by the port instead of by polling, so no timeout exceptions while idle
                // and no delay when the ESP sends something.
                _dataArrived.WaitOne(ReadTimeoutMs);

                if (_readerStop)
                {
                    break;
                }

                ReadAvailableBytes();
            }
            catch (Exception exc)
            {
                if (!_readerStop)
                {
                    EspLog.Write($"ReadLoop(): receive failed: {exc.GetType().Name}: {exc.Message}");
                }

                break;
            }
        }

        EspLog.Write("ReadLoop(): stopped");
    }

    /// <summary>
    /// Drains everything the port has buffered. Only the reader thread reads, so
    /// <see cref="SerialPort.BytesToRead"/> cannot go stale between the two calls.
    /// </summary>
    private void ReadAvailableBytes()
    {
        while (!_readerStop)
        {
            var buffered = _comPort.BytesToRead;

            if (buffered <= 0)
            {
                return;
            }

            var read = _comPort.Read(_readBuffer, 0, Math.Min(buffered, _readBuffer.Length));

            if (read <= 0)
            {
                return;
            }

            EspLog.Write($"ReadLoop(): read {read} bytes: {EspLog.Hex(_readBuffer.AsSpan(0, read))}");

            HandleBytes(_readBuffer.AsSpan(0, read));
        }
    }

    private void HandleBytes(ReadOnlySpan<byte> bytes)
    {
        // Only the reader thread touches the framer.
        var frames = _framer.Push(bytes);

        EspLog.Write($"ReadLoop(): framer produced {frames.Count} complete frame(s)");

        foreach (var frame in frames)
        {
            EspLog.Write($"frame: '{frame}'");

            if (!EspMessageParser.TryParse(frame, EspProtocol.MaxSlots, out var message))
            {
                EspLog.Write($"REJECTED frame (not a valid hello/press): '{frame}'");
                continue;
            }

            EspLog.Write($"parsed: kind={message.Kind} player={message.Player} eventId={message.EventId} version={message.Version}");

            switch (message.Kind)
            {
                case EspIncomingKind.Hello:
                    EspLog.Write("-> hello: sending state snapshot");
                    UI.Execute(ScheduleStateSend, exc => EspLog.Write($"ESP hello error: {exc}"));
                    break;

                case EspIncomingKind.Press:
                    var player = message.Player;
                    var eventId = message.EventId;
                    EspLog.Write($"-> press: dispatching to UI thread (player={player}, eventId={eventId})");
                    UI.Execute(
                        () => DispatchPress(player, eventId),
                        exc => EspLog.Write($"ESP press error: {exc}"));
                    break;
            }
        }
    }

    private void DispatchPress(int player, long eventId)
    {
        EspLog.Write($"DispatchPress(player={player}, eventId={eventId}): canPress={_canPress}, gamePlayers={Listener.GamePlayers.Count()}");

        if (_pressDeduplicator.IsDuplicate(player, eventId))
        {
            EspLog.Write($"DispatchPress: DUPLICATE (player={player}, eventId={eventId})");
            SendFeedback(player, eventId, EspFeedbackKind.Duplicate);
            return;
        }

        if (player >= Listener.GamePlayers.Count())
        {
            EspLog.Write($"DispatchPress: OUT OF RANGE player={player} (players={Listener.GamePlayers.Count()})");
            SendFeedback(player, eventId, EspFeedbackKind.OutOfRange);
            return;
        }

        var accepted = Listener.OnKeyPressed((GameKey)player);
        EspLog.Write($"DispatchPress: OnKeyPressed((GameKey){player}) -> accepted={accepted}");
        SendFeedback(player, eventId, accepted ? EspFeedbackKind.Accepted : EspFeedbackKind.Rejected);
    }

    private void SendFeedback(int player, long eventId, string kind)
    {
        EspLog.Write($"SendFeedback: player={player}, eventId={eventId}, kind={kind}");
        _ = WriteAsync(new EspFeedbackMessage
        {
            Player = player,
            EventId = eventId,
            Kind = kind,
        });
    }

    private EspGameStateMessage BuildStateSnapshot()
    {
        var players = new List<EspPlayerStateMessage>();
        int? selectedPlayer = null;

        var index = 0;
        foreach (var player in Listener.GamePlayers)
        {
            var excluded = Listener.IsBuzzerExcluded(player);
            var selected = player.IsSelected && !excluded;
            if (selected)
            {
                selectedPlayer = index;
            }

            players.Add(new EspPlayerStateMessage
            {
                Index = index,
                Name = player.Name,
                Sum = player.Sum,
                Selected = selected,
                Excluded = excluded,
            });
            EspLog.Write($"MSG: {index} {player.Name} {player.Sum}");
            index++;
        }

        return new EspGameStateMessage
        {
            CanPress = _canPress,
            SelectedPlayer = selectedPlayer,
            Players = players,
        };
    }

    /// <summary>
    /// Debounces state pushes and always sends the latest snapshot. Must run on the UI thread.
    /// </summary>
    private void ScheduleStateSend()
    {
        _sendCancellation?.Cancel();
        _sendCancellation = new CancellationTokenSource();
        var token = _sendCancellation.Token;

        _ = SendLatestStateAsync(token);
    }

    private async Task SendLatestStateAsync(CancellationToken token)
    {
        try
        {
            // Allow rapid updates to settle; a newer update cancels this one.
            await Task.Delay(StateDebounceMs, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Build the snapshot fresh on the UI thread so no stale data is sent last.
        UI.Execute(
            () => _ = WriteAsync(BuildStateSnapshot()),
            exc => EspLog.Write($"ESP state error: {exc}"));
    }

    private async Task WriteAsync(EspOutboundMessage message)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (!_comPort.IsOpen)
            {
                EspLog.Write($"WriteAsync skipped (port closed): {message.Type}");
                return;
            }

            message.Sequence = Interlocked.Increment(ref _sequence);
            var frame = JsonSerializer.Serialize((object)message, EspProtocol.JsonOptions) + "\n";
            EspLog.Write($"TX {message.Type} seq={message.Sequence}: {frame.TrimEnd()}");

            // Go through the stream and await it. SerialPort.Write would block the caller - which is
            // often the UI thread, i.e. exactly the thread that has to dispatch the next press - on
            // the same overlapped-I/O completion callback that makes SerialPort.Read slow.
            var bytes = Encoding.UTF8.GetBytes(frame);
            await _comPort.BaseStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }
        catch (Exception exc)
        {
            EspLog.Write($"ESP write error: {exc}");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static void ShowError(string error) => System.Windows.MessageBox.Show(
        error,
        MainViewModel.ProductName,
        System.Windows.MessageBoxButton.OK,
        System.Windows.MessageBoxImage.Error);

    public void OnStage(string stageName) => OnPlayersChanged();

    public void AskStake(string connectionId, int maximum) => OnPlayersChanged();

    public void AskTextAnswer() => OnPlayersChanged();

    public void AskOralAnswer(string connectionId) => OnPlayersChanged();

    public void Cancel() => OnPlayersChanged();
}
