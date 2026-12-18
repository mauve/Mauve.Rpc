namespace Mauve.Rpc.Protocol;

/// <summary>Identifies the kind of message.</summary>
public enum MessageType
{
    /// <summary>A request, encoded as <c>req</c>.</summary>
    Request,
    /// <summary>A response, encoded as <c>res</c>.</summary>
    Response,
    /// <summary>A notification, encoded as <c>not</c>.</summary>
    Notification,
    /// <summary>A cancellation request, encoded as <c>can</c>.</summary>
    Cancel,
    /// <summary>A cancellation response, encoded as <c>crs</c>.</summary>
    CancelResponse
}

/// <summary>Converts message types to and from their case-sensitive wire tokens.</summary>
public static class MessageTypeCodec
{
    /// <summary>Returns the three-character wire token for a message type.</summary>
    public static string ToString(MessageType messageType) => messageType switch
    {
        MessageType.Request => "req",
        MessageType.Response => "res",
        MessageType.Notification => "not",
        MessageType.Cancel => "can",
        MessageType.CancelResponse => "crs",
        _ => throw new ArgumentOutOfRangeException(nameof(messageType), "Unsupported message type.")
    };

    /// <summary>Parses a case-sensitive three-character wire token.</summary>
    public static MessageType Parse(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return TryParse(token.AsSpan(), out MessageType messageType)
            ? messageType
            : throw new FormatException("Invalid RPC message type token.");
    }

    /// <summary>Attempts to parse a case-sensitive three-character wire token.</summary>
    public static bool TryParse(string? token, out MessageType messageType)
    {
        if (token is null)
        {
            return Fail(out messageType);
        }

        return TryParse(token.AsSpan(), out messageType);
    }

    internal static bool TryParse(ReadOnlySpan<byte> token, out MessageType messageType)
    {
        if (token.Length != 3 || token[0] > 127 || token[1] > 127 || token[2] > 127)
        {
            return Fail(out messageType);
        }

        Span<char> characters = stackalloc char[3];
        characters[0] = (char)token[0];
        characters[1] = (char)token[1];
        characters[2] = (char)token[2];
        return TryParse(characters, out messageType);
    }

    private static bool TryParse(ReadOnlySpan<char> token, out MessageType messageType)
    {
        switch (token)
        {
            case "req":
                messageType = MessageType.Request;
                return true;
            case "res":
                messageType = MessageType.Response;
                return true;
            case "not":
                messageType = MessageType.Notification;
                return true;
            case "can":
                messageType = MessageType.Cancel;
                return true;
            case "crs":
                messageType = MessageType.CancelResponse;
                return true;
            default:
                return Fail(out messageType);
        }
    }

    private static bool Fail(out MessageType messageType)
    {
        messageType = default;
        return false;
    }
}
