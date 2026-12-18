using System.Buffers;
using System.Text;
using System.Text.Json;
using Mauve.Cli.Declarations;
using Mauve.Cli.Invocation;
using Mauve.Cli.Validation;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Mauve.Rpc.Transport.Unix;

namespace Mauve.Rpc.Cli;

[CliCommand("mauve-rpc", IsRoot = true, Description = "Raw TCP/Unix RPC diagnostic client and server. No encryption or authentication.")]
[CliChild<ServerCommand>]
[CliChild<ClientCommand>]
internal sealed partial class RootCommand
{
    [CliHandler]
    internal int Run()
    {
        Console.WriteLine("Use server <url> or client <url> <target> [payload]. See --help.");
        return 0;
    }
}

[CliCommand("server", Description = "Serve /hello, /error, and /echo. WARNING: /echo returns all received data, including secrets.")]
internal sealed partial class ServerCommand
{
    [CliArgument]
    [CliValidator<ListenEndpointValidator>]
    public required Uri Url { get; init; }

    [CliHandler]
    internal async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        ITransportListener listener = CliTransport.Listen(Url);
        await using var server = new RpcServer(listener)
        {
            OnError = _ => Console.Error.WriteLine("RPC1005: Request or session failed; inspect peer behavior and configured limits."),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = CliHandlers.HandleAsync;
                return Task.CompletedTask;
            }
        };
        Console.Error.WriteLine("WARNING: /echo exposes all message fields and payload bytes. Do not send sensitive data.");
        Task run = server.RunAsync(cancellationToken);
        Console.WriteLine($"Listening {listener.Endpoint}");
        await run.ConfigureAwait(false);
        return cancellationToken.IsCancellationRequested ? 130 : 0;
    }
}

[CliCommand("client", Description = "Send one request. Optional text is payload two; arguments are omitted.")]
internal sealed partial class ClientCommand
{
    [CliArgument]
    [CliValidator<ConnectEndpointValidator>]
    public required Uri Url { get; init; }

    [CliArgument]
    [CliNotEmpty]
    [CliValidator<TargetValidator>]
    public required string Target { get; init; }

    [CliArgument(MinimumValues = 0)]
    public string? Payload { get; init; }

    [CliHandler]
    internal async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        await using var client = new RpcClient(await CliTransport.ConnectAsync(Url, cancellationToken).ConfigureAwait(false));
        List<Payload> payloads = Payload is null ? [] :
            [new("body", "text/plain", new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(Payload)))];
        Message response = await client.Request(Target, "", new byte[26], [],
            ReadOnlyMemory<byte>.Empty, payloads, cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"Status: {response.StatusCode}");
        foreach (Payload payload in response.Payloads)
        {
            string value = payload.ContentType == "text/plain" ?
                JsonEncodedText.Encode(Encoding.UTF8.GetString(payload.Content.ToArray())).ToString() :
                Convert.ToBase64String(payload.Content.ToArray());
            Console.WriteLine($"{JsonEncodedText.Encode(payload.Name)} ({JsonEncodedText.Encode(payload.ContentType)}): {value}");
        }

        return response.StatusCode is >= 200 and < 300 ? 0 : 1;
    }
}

internal static class CliTransport
{
    internal static ITransportListener Listen(Uri url) => url.Scheme switch
    {
        "tcp" => TcpTransport.Listen(url),
        "unix" => UnixTransport.Listen(url),
        _ => throw new CliExitCodeException(2, "RPC1006: Unsupported endpoint scheme.")
    };

    internal static async ValueTask<ITransportConnection> ConnectAsync(Uri url, CancellationToken cancellationToken) =>
        url.Scheme switch
        {
            "tcp" => await TcpTransport.ConnectAsync(url, cancellationToken: cancellationToken).ConfigureAwait(false),
            "unix" => await UnixTransport.ConnectAsync(url, cancellationToken: cancellationToken).ConfigureAwait(false),
            _ => throw new CliExitCodeException(2, "RPC1006: Unsupported endpoint scheme.")
        };
}

internal sealed class ListenEndpointValidator : ICliValidator<Uri>
{
    public static ValueValidationOutcome Validate(Uri? value, ValidationContext context) => EndpointValidation.Validate(value, listening: true);
}

internal sealed class ConnectEndpointValidator : ICliValidator<Uri>
{
    public static ValueValidationOutcome Validate(Uri? value, ValidationContext context) => EndpointValidation.Validate(value, listening: false);
}

internal static class EndpointValidation
{
    internal static ValueValidationOutcome Validate(Uri? value, bool listening)
    {
        try
        {
            if (value is null || !value.IsAbsoluteUri)
            {
                throw new ArgumentException("Expected an absolute endpoint.");
            }

            switch (value.Scheme)
            {
                case "tcp":
                    TransportEndpoints.Tcp(value, listening);
                    break;
                case "unix":
                    TransportEndpoints.Unix(value);
                    break;
                default:
                    throw new ArgumentException("Unsupported transport scheme.");
            }

            return ValueValidationOutcome.Success;
        }
        catch (ArgumentException)
        {
            return ValueValidationOutcome.Failure("RPC1006", message:
                "RPC1006: Use tcp://IP:PORT/ or unix:///absolute/path.sock without credentials, query, or fragment.");
        }
    }
}

internal sealed class TargetValidator : ICliValidator<string>
{
    public static ValueValidationOutcome Validate(string? value, ValidationContext context) =>
        value is { Length: > 0 and <= ushort.MaxValue } && value.All(character => character <= 0x7f) ?
            ValueValidationOutcome.Success :
            ValueValidationOutcome.Failure("RPC1007", message: "RPC1007: The target must be nonempty ASCII and fit a uint16 byte length.");
}
