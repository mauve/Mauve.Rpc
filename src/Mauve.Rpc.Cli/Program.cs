using Mauve.Cli.Invocation;
using System.Runtime.InteropServices;

namespace Mauve.Rpc.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var lifetime = new CancellationTokenSource();
        using PosixSignalRegistration? terminate = OperatingSystem.IsWindows() ? null :
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                lifetime.Cancel();
            });
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            lifetime.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            var options = new CliHostOptionsBuilder()
                .MapException<IOException>(1, "RPC1001: Connection failed; check the endpoint and peer.")
                .MapException<System.Net.Sockets.SocketException>(1, "RPC1002: Socket operation failed; check the endpoint and permissions.")
                .MapException<FormatException>(1, "RPC1003: The peer sent an invalid RPC frame.")
                .MapException<PlatformNotSupportedException>(1, "RPC1004: The requested transport is not supported on this platform.")
                .MapException<ArgumentException>(2, "RPC1007: Invalid request metadata; check the target and configured limits.")
                .Build();
            return await CliInvoker.RunAsync<RootCommand>(args, options, lifetime.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }
}
