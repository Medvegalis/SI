using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace SImulator.ViewModel.ButtonManagers.Esp;

/// <summary>
/// Parses and validates incoming ESP bridge frames.
/// </summary>
public static class EspMessageParser
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Parses a single frame into a validated incoming message.
    /// </summary>
    /// <param name="frame">Newline-trimmed frame text.</param>
    /// <param name="maxSlots">Exclusive upper bound for the zero-based player slot.</param>
    /// <param name="message">Parsed message when the method returns true.</param>
    /// <returns>true when the frame is a valid hello or press; false for unknown or invalid frames.</returns>
    public static bool TryParse(string frame, int maxSlots, [NotNullWhen(true)] out EspIncomingMessage? message)
    {
        message = null;

        if (string.IsNullOrWhiteSpace(frame))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(frame);
            var root = doc.RootElement;
            EspLog.Write($"TryParse: raw root {root.ToString()}");

            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            switch (typeElement.GetString())
            {
                case "hello":
                    var hello = root.Deserialize<EspHelloMessage>(Options);

                    if (hello == null)
                    {
                        return false;
                    }

                    message = new EspIncomingMessage(EspIncomingKind.Hello, hello.Version, -1, -1);
                    return true;

                case "press":
                    var press = root.Deserialize<EspButtonPressMessage>(Options);

                    if (press == null || press.Player < 0 || press.Player >= maxSlots)
                    {
                        return false;
                    }

                    message = new EspIncomingMessage(EspIncomingKind.Press, 0, press.Player, press.EventId);
                    return true;

                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
