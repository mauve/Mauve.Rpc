using System.Net;

namespace Mauve.Rpc.Transport;

/// <summary>Strict URL conventions shared by socket transports.</summary>
public static class TransportEndpoints
{
    public static IPEndPoint Tcp(Uri uri, bool listening)
    {
        Validate(uri, "tcp");
        if (uri.AbsolutePath != "/" || !IPAddress.TryParse(uri.DnsSafeHost, out IPAddress? address) ||
            uri.Port < (listening ? 0 : 1) || uri.Port > ushort.MaxValue)
        {
            throw new ArgumentException("Expected tcp://IP:PORT/ (bracket IPv6 addresses).", nameof(uri));
        }

        return new IPEndPoint(address, uri.Port);
    }

    public static string Unix(Uri uri)
    {
        Validate(uri, "unix");
        string path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (uri.Authority.Length != 0 || !Path.IsPathFullyQualified(path) || path.Contains('\0') ||
            path == "/")
        {
            throw new ArgumentException("Expected unix:///absolute/path.sock without an authority.", nameof(uri));
        }

        return path;
    }

    private static void Validate(Uri uri, string scheme)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != scheme || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException($"Expected an absolute {scheme} URL without credentials, query, or fragment.", nameof(uri));
        }
    }
}
