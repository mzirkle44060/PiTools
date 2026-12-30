using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace DotnetBash;

/// <summary>
/// How a program without rights asks a helper that runs as root to do one thing. The program connects to a socket;
/// systemd starts the helper for that one request. Each side sends one line of JSON.
/// </summary>
internal static class HelperSocket
{
    // A helper that runs as root shouldn't trust the other side to be reasonable. The longest thing in a request is a
    // sign-in to a cloud drive, of a few thousand characters.
    private const int MaxRequest = 32 * 1024;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);

    /// <summary>For the program without rights.</summary>
    public static async Task<TReply> AskAsync<TRequest, TReply>(
        string socketPath, TRequest request, TimeSpan timeout, CancellationToken cancellationToken)
        where TReply : class
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), stop.Token);
        await using var stream = new NetworkStream(socket);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n"), stop.Token);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? reply = await reader.ReadLineAsync(stop.Token);
        return (string.IsNullOrEmpty(reply) ? null : JsonSerializer.Deserialize<TReply>(reply))
            ?? throw new IOException("The helper didn't answer.");
    }

    /// <summary>For the program without rights, if the helper goes on answering. Ends when the helper does.</summary>
    public static async IAsyncEnumerable<TReply> AskForManyAsync<TRequest, TReply>(
        string socketPath, TRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        where TReply : class
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
        await using var stream = new NetworkStream(socket);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n"), cancellationToken);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(cancellationToken) is string line)
            if (JsonSerializer.Deserialize<TReply>(line) is { } reply)
                yield return reply;
    }

    /// <summary>For the helper. Returns null if the request makes no sense.</summary>
    public static async Task<TRequest?> ReadRequestAsync<TRequest>(Stream input) where TRequest : class
    {
        using var stop = new CancellationTokenSource(ReadTimeout);
        byte[] buffer = new byte[MaxRequest];
        int length = 0;
        while (length < buffer.Length && !buffer.AsSpan(0, length).Contains((byte)'\n'))
        {
            int count = await input.ReadAsync(buffer.AsMemory(length), stop.Token);
            if (count == 0)
                return null;
            length += count;
        }
        try
        {
            return JsonSerializer.Deserialize<TRequest>(buffer.AsSpan(0, length));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>For the helper.</summary>
    public static async Task ReplyAsync<TReply>(Stream output, TReply reply) =>
        await output.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply) + "\n"));
}
