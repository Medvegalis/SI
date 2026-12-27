using NUnit.Framework;
using SImulator.ViewModel.ButtonManagers.Esp;
using System.Text;
using System.Text.Json;

namespace SImulator.ViewModel.Tests;

[TestFixture]
public sealed class EspSerialFramerTests
{
    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    [Test]
    public void Push_FragmentedFrame_ReturnsFrameOnlyWhenNewlineArrives()
    {
        var framer = new EspSerialFramer();

        Assert.That(framer.Push(Bytes("{\"type\":\"he")), Is.Empty);
        Assert.That(framer.Push(Bytes("llo\",\"version\":1}\n")), Is.EqualTo(new[] { "{\"type\":\"hello\",\"version\":1}" }));
    }

    [Test]
    public void Push_MultipleFramesInOneReceive_ReturnsAllFrames()
    {
        var framer = new EspSerialFramer();

        var frames = framer.Push(Bytes("{\"type\":\"hello\",\"version\":1}\n{\"type\":\"press\",\"player\":0,\"eventId\":42}\n"));

        Assert.That(frames, Is.EqualTo(new[]
        {
            "{\"type\":\"hello\",\"version\":1}",
            "{\"type\":\"press\",\"player\":0,\"eventId\":42}",
        }));
    }

    [Test]
    public void Push_CrlfTerminatedFrame_TrimsCarriageReturn()
    {
        var framer = new EspSerialFramer();

        var frames = framer.Push(Bytes("{\"type\":\"hello\",\"version\":1}\r\n"));

        Assert.That(frames, Is.EqualTo(new[] { "{\"type\":\"hello\",\"version\":1}" }));
    }

    [Test]
    public void Push_NoNewline_BuffersWithoutReturning()
    {
        var framer = new EspSerialFramer();

        Assert.That(framer.Push(Bytes("partial")), Is.Empty);
        Assert.That(framer.Push(Bytes("-frame\n")), Is.EqualTo(new[] { "partial-frame" }));
    }
}

[TestFixture]
public sealed class EspMessageParserTests
{
    [Test]
    public void TryParse_ValidHello_ReturnsHello()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"hello\",\"version\":1}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.True);
        Assert.That(message!.Kind, Is.EqualTo(EspIncomingKind.Hello));
        Assert.That(message.Version, Is.EqualTo(1));
    }

    [Test]
    public void TryParse_ValidPress_ReturnsPressWithPlayerAndEventId()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"press\",\"player\":3,\"eventId\":42}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.True);
        Assert.That(message!.Kind, Is.EqualTo(EspIncomingKind.Press));
        Assert.That(message.Player, Is.EqualTo(3));
        Assert.That(message.EventId, Is.EqualTo(42));
    }

    [Test]
    public void TryParse_PressWithEventIdBeyondIntRange_IsAccepted()
    {
        // The ESP bridge derives eventId from an unsigned counter (e.g. millis()),
        // so values above int.MaxValue must not be rejected.
        var ok = EspMessageParser.TryParse("{\"type\":\"press\",\"player\":0,\"eventId\":3608336719}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.True);
        Assert.That(message!.Kind, Is.EqualTo(EspIncomingKind.Press));
        Assert.That(message.Player, Is.EqualTo(0));
        Assert.That(message.EventId, Is.EqualTo(3608336719L));
    }

    [Test]
    public void TryParse_MaxSlotIndex_IsAccepted()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"press\",\"player\":5,\"eventId\":1}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.True);
        Assert.That(message!.Player, Is.EqualTo(5));
    }

    [Test]
    public void TryParse_InvalidJson_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("not-json", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_UnknownType_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"ping\"}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_MissingType_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("{\"player\":0}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_NonObjectRoot_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("[1,2,3]", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_NegativePlayer_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"press\",\"player\":-1,\"eventId\":1}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_OutOfRangePlayer_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("{\"type\":\"press\",\"player\":6,\"eventId\":1}", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }

    [Test]
    public void TryParse_WhitespaceFrame_ReturnsFalse()
    {
        var ok = EspMessageParser.TryParse("   ", EspProtocol.MaxSlots, out var message);

        Assert.That(ok, Is.False);
        Assert.That(message, Is.Null);
    }
}

[TestFixture]
public sealed class EspGameStateMessageTests
{
    [Test]
    public void Serialize_ProducesExpectedWireFormat()
    {
        var state = new EspGameStateMessage
        {
            Sequence = 18,
            CanPress = true,
            SelectedPlayer = 1,
            Players = new[]
            {
                new EspPlayerStateMessage { Index = 0, Name = "Ana", Sum = 100, Selected = false, Excluded = true },
                new EspPlayerStateMessage { Index = 1, Name = "Ben", Sum = 200, Selected = true },
            },
        };

        var json = JsonSerializer.Serialize(state, EspProtocol.JsonOptions);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.That(root.GetProperty("type").GetString(), Is.EqualTo("state"));
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("sequence").GetInt32(), Is.EqualTo(18));
        Assert.That(root.GetProperty("canPress").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("selectedPlayer").GetInt32(), Is.EqualTo(1));

        var players = root.GetProperty("players");
        Assert.That(players.GetArrayLength(), Is.EqualTo(2));
        Assert.That(players[0].GetProperty("index").GetInt32(), Is.EqualTo(0));
        Assert.That(players[0].GetProperty("name").GetString(), Is.EqualTo("Ana"));
        Assert.That(players[0].GetProperty("sum").GetInt32(), Is.EqualTo(100));
        Assert.That(players[0].GetProperty("selected").GetBoolean(), Is.False);
        Assert.That(players[0].GetProperty("excluded").GetBoolean(), Is.True);
        Assert.That(players[1].TryGetProperty("excluded", out _), Is.False);
    }

    [Test]
    public void Serialize_DisarmedState_EmitsFalseCanPressAndNullSelectedPlayer()
    {
        var state = new EspGameStateMessage
        {
            Sequence = 3,
            CanPress = false,
            SelectedPlayer = null,
            Players = Array.Empty<EspPlayerStateMessage>(),
        };

        var json = JsonSerializer.Serialize(state, EspProtocol.JsonOptions);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.That(root.GetProperty("canPress").GetBoolean(), Is.False);
        Assert.That(root.GetProperty("selectedPlayer").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(root.GetProperty("players").GetArrayLength(), Is.EqualTo(0));
    }
}

[TestFixture]
public sealed class EspFeedbackMessageTests
{
    [Test]
    public void Serialize_ProducesExpectedWireFormat()
    {
        var feedback = new EspFeedbackMessage
        {
            Sequence = 7,
            Player = 2,
            EventId = 42,
            Kind = EspFeedbackKind.Rejected,
        };

        var json = JsonSerializer.Serialize(feedback, EspProtocol.JsonOptions);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.That(root.GetProperty("type").GetString(), Is.EqualTo("feedback"));
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("sequence").GetInt32(), Is.EqualTo(7));
        Assert.That(root.GetProperty("player").GetInt32(), Is.EqualTo(2));
        Assert.That(root.GetProperty("eventId").GetInt32(), Is.EqualTo(42));
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("rejected"));
    }
}

[TestFixture]
public sealed class EspPressDeduplicatorTests
{
    [Test]
    public void IsDuplicate_NewEvent_ReturnsFalseThenTrueOnRepeat()
    {
        var dedup = new EspPressDeduplicator();

        Assert.That(dedup.IsDuplicate(0, 1), Is.False);
        Assert.That(dedup.IsDuplicate(0, 1), Is.True);
    }

    [Test]
    public void IsDuplicate_SameEventDifferentPlayer_IsNotDuplicate()
    {
        var dedup = new EspPressDeduplicator();

        Assert.That(dedup.IsDuplicate(0, 1), Is.False);
        Assert.That(dedup.IsDuplicate(1, 1), Is.False);
    }

    [Test]
    public void IsDuplicate_EvictsOldestEntryWhenCapacityExceeded()
    {
        var dedup = new EspPressDeduplicator(capacity: 2);

        Assert.That(dedup.IsDuplicate(0, 1), Is.False);
        Assert.That(dedup.IsDuplicate(0, 2), Is.False);
        // Evicts (0, 1)
        Assert.That(dedup.IsDuplicate(0, 3), Is.False);

        // (0, 1) was evicted, so it is accepted again.
        Assert.That(dedup.IsDuplicate(0, 1), Is.False);
    }
}
