namespace Mauve.Rpc.Protocol;

/// <summary>Describes whether an incremental parser needs more input, completed, or failed.</summary>
public enum ParseStatus
{
    /// <summary>More input is needed.</summary>
    NeedMoreData,
    /// <summary>The item is complete; subsequent input was not consumed.</summary>
    Completed,
    /// <summary>The item is invalid and the parser cannot continue.</summary>
    Error
}

/// <summary>Identifies a parsing failure without exposing input contents.</summary>
public enum ParseError
{
    /// <summary>No error occurred.</summary>
    None,
    /// <summary>A supplied limit, frame length, or receiver is invalid.</summary>
    InvalidConfiguration,
    /// <summary>The supplied frame length exceeds its configured limit.</summary>
    FrameTooLarge,
    /// <summary>The declared or parsed message exceeds its configured limit.</summary>
    MessageTooLarge,
    /// <summary>The header version is not supported.</summary>
    UnsupportedVersion,
    /// <summary>The header size is smaller than the fixed prefix.</summary>
    InvalidHeaderSize,
    /// <summary>The header size exceeds its configured limit.</summary>
    HeaderTooLarge,
    /// <summary>The header is truncated internally or has trailing bytes.</summary>
    InvalidHeader,
    /// <summary>The message type is not supported.</summary>
    InvalidMessageType,
    /// <summary>A header string contains non-ASCII bytes.</summary>
    InvalidAscii,
    /// <summary>The target is empty.</summary>
    InvalidTarget,
    /// <summary>A custom header name is not a nonempty HTTP token.</summary>
    InvalidHeaderName,
    /// <summary>A custom header name occurs more than once with identical spelling.</summary>
    DuplicateHeaderName,
    /// <summary>The payload count exceeds its configured limit.</summary>
    TooManyPayloads,
    /// <summary>A payload size exceeds its configured limit.</summary>
    PayloadTooLarge,
    /// <summary>The payload framing version is not supported.</summary>
    UnsupportedPayloadVersion,
    /// <summary>A payload name is empty or duplicated.</summary>
    InvalidPayloadName,
    /// <summary>The arguments descriptor has an invalid name or content type.</summary>
    InvalidArguments,
    /// <summary>End of input was declared before the item was complete.</summary>
    UnexpectedEnd
}

/// <summary>The result of consuming a chunk or declaring end of input.</summary>
/// <param name="Status">The state after this operation.</param>
/// <param name="BytesConsumed">The number of bytes consumed from this call's chunk.</param>
/// <param name="Error">The error code, or <see cref="ParseError.None"/> on success.</param>
public readonly record struct ParseResult(ParseStatus Status, int BytesConsumed, ParseError Error);
