using System.Buffers;
using System.Text;
using System.Text.Json;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc.Cli;

internal static class CliHandlers
{
    internal static Task HandleAsync(RpcIncomingRequestFlow flow, CancellationToken cancellationToken) =>
        flow.Request.Target switch
        {
            "/error" => flow.RespondAsync(500, [], [], cancellationToken),
            "/hello" => flow.RespondAsync(200, Text("hello"), [], cancellationToken),
            "/echo" => EchoAsync(flow.Request, flow.RespondAsync, cancellationToken),
            _ => flow.RespondAsync(404, [], [], cancellationToken)
        };

    private static async Task EchoAsync(Message request, RpcRespondAsync respond, CancellationToken cancellationToken)
    {
        try
        {
            string echo = Describe(request);
            await respond(200, Text(echo), [], cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentOutOfRangeException)
        {
            await respond(413, [], [], cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<Payload> Text(string text) =>
    [
        new("arguments", "cbor", ReadOnlySequence<byte>.Empty),
        new("body", "text/plain", new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(text)))
    ];

    internal static string Describe(Message message)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("messageType", message.MessageType.ToString());
            json.WriteNumber("flowId", message.FlowId);
            json.WriteNumber("messageId", message.MessageId);
            json.WriteNumber("statusCode", message.StatusCode);
            json.WriteBase64String("traceParent", message.TraceParent.Span);
            json.WriteString("target", message.Target);
            json.WriteString("authorization", message.Authorization);
            json.WriteStartObject("headers");
            foreach (var (key, value) in message.Headers)
            {
                json.WriteString(key, value);
            }

            json.WriteEndObject();
            json.WriteStartArray("payloads");
            foreach (Payload payload in message.Payloads)
            {
                json.WriteStartObject();
                json.WriteString("name", payload.Name);
                json.WriteString("contentType", payload.ContentType);
                json.WriteNumber("length", payload.Content.Length);
                json.WriteBase64String("contentBase64", payload.Content.ToArray());
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        if (stream.Length > 8 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(message), "Echo exceeds the response payload limit.");
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }
}
