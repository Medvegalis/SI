using System.Text.Json;
using System.Text.Json.Serialization;

namespace SImulator.ViewModel.ButtonManagers.Esp;

/// <summary>
/// Defines constants shared by the ESP32 button serial protocol.
/// </summary>
public static class EspProtocol
{
    /// <summary>
    /// Current protocol version.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// Fixed number of physical button slots exposed by the ESP bridge.
    /// Player slots are zero-based; button 0 maps to the first player.
    /// </summary>
    public const int MaxSlots = 6;

    /// <summary>
    /// Shared JSON serializer options using camelCase property names to match the wire format.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}

/// <summary>
/// Base class for messages sent from the PC to the ESP bridge.
/// </summary>
public abstract class EspOutboundMessage
{
    public abstract string Type { get; }

    public int Version { get; init; } = EspProtocol.Version;

    /// <summary>
    /// Monotonically increasing sequence number assigned by the serial writer at send time.
    /// </summary>
    public int Sequence { get; set; }
}

/// <summary>
/// Hello message sent by the ESP bridge on connect or reset.
/// </summary>
public sealed class EspHelloMessage
{
    public string Type { get; set; } = "hello";

    public int Version { get; set; }
}

/// <summary>
/// Button press request sent by the ESP bridge.
/// </summary>
public sealed class EspButtonPressMessage
{
    public string Type { get; set; } = "press";

    /// <summary>
    /// Zero-based player slot that was pressed.
    /// </summary>
    public int Player { get; set; }

    /// <summary>
    /// ESP-side event identifier used for duplicate detection. Widened to 64 bits because
    /// the bridge derives it from an unsigned counter (e.g. ESP32 millis()) that exceeds
    /// <see cref="int.MaxValue"/>.
    /// </summary>
    public long EventId { get; set; }
}

/// <summary>
/// Full game-state snapshot sent by the PC to the ESP bridge.
/// </summary>
public sealed class EspGameStateMessage : EspOutboundMessage
{
    public override string Type => "state";

    /// <summary>
    /// Whether the ESP buttons are currently armed and may accept presses.
    /// </summary>
    public bool CanPress { get; init; }

    /// <summary>
    /// Zero-based index of the currently selected/answering player, or null.
    /// </summary>
    public int? SelectedPlayer { get; init; }

    public IReadOnlyList<EspPlayerStateMessage> Players { get; init; } = Array.Empty<EspPlayerStateMessage>();
}

/// <summary>
/// Per-player state within a game-state snapshot.
/// </summary>
public sealed class EspPlayerStateMessage
{
    public int Index { get; init; }

    public string Name { get; init; } = "";

    public int Sum { get; init; }

    public bool Selected { get; init; }

    /// <summary>
    /// Whether the player is locked out for the current question.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Excluded { get; init; }
}

/// <summary>
/// Known values for <see cref="EspFeedbackMessage.Kind"/>.
/// </summary>
public static class EspFeedbackKind
{
    /// <summary>The press was accepted.</summary>
    public const string Accepted = "accepted";

    /// <summary>The press was rejected by game logic (late, blocked, or already selected).</summary>
    public const string Rejected = "rejected";

    /// <summary>The press referenced a player slot that does not exist.</summary>
    public const string OutOfRange = "out_of_range";

    /// <summary>The press was a duplicate of an already-processed event.</summary>
    public const string Duplicate = "duplicate";
}

/// <summary>
/// One-shot feedback for a specific press, sent so the ESP side can show
/// accepted/rejected/late outcomes without duplicating game logic.
/// </summary>
public sealed class EspFeedbackMessage : EspOutboundMessage
{
    public override string Type => "feedback";

    public int Player { get; init; }

    public long EventId { get; init; }

    public string Kind { get; init; } = EspFeedbackKind.Rejected;
}

/// <summary>
/// Kind of a validated incoming ESP message.
/// </summary>
public enum EspIncomingKind
{
    Hello,
    Press,
}

/// <summary>
/// Validated incoming ESP message.
/// </summary>
public sealed record EspIncomingMessage(EspIncomingKind Kind, int Version, int Player, long EventId);
