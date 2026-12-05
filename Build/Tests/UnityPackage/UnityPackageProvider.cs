#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal sealed class UnityPackageProvider : IDisposable
{
    internal const string Model = "fixture-model";
    internal const string ToolName = "package_probe";
    internal const int ToolInput = 41;
    internal const string Prompt = "Run the Unity package gate probe.";
    internal const string Reply = "Unity package gate probe complete.";
    private const string CallId = "call_package_probe";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    internal UnityPackageProvider(CancellationToken cancellationToken)
    {
        _listener.Start();
        Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1");
        Serving = ServeAsync(cancellationToken);
    }

    internal Uri Endpoint { get; }
    internal Task Serving { get; }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        for (int request = 0; request < 2; request++)
        {
            using var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            client.ReceiveTimeout = client.SendTimeout = 5000;
            using var stream = client.GetStream();
            Respond(stream, expectToolResult: request == 1);
        }
    }

    private static void Respond(NetworkStream stream, bool expectToolResult)
    {
        Require(ReadLine(stream) == "POST /v1/chat/completions HTTP/1.1", "Unexpected fixture request line.");
        int length = 0;
        for (int i = 0; ; i++)
        {
            Require(i < 64, "Too many fixture request headers.");
            string header = ReadLine(stream);
            if (header.Length == 0)
                break;
            const string name = "Content-Length:";
            if (header.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                length = int.Parse(header[name.Length..], CultureInfo.InvariantCulture);
        }
        Require(length is > 0 and <= 65536, "Unexpected fixture request size.");
        var request = new byte[length];
        stream.ReadExactly(request);
        using var document = JsonDocument.Parse(request);
        var root = document.RootElement;
        Require(root.GetProperty("model").GetString() == Model && root.GetProperty("stream").GetBoolean(),
            "Expected a streaming request for the fixture model.");
        var last = root.GetProperty("messages").EnumerateArray().Last();

        object delta;
        string finish;
        if (expectToolResult)
        {
            Require(last.GetProperty("role").GetString() == "tool" && last.GetProperty("tool_call_id").GetString() == CallId,
                "Expected a result for the fixture tool call.");
            Require(ReadText(last.GetProperty("content")) == (ToolInput + 1).ToString(CultureInfo.InvariantCulture),
                "The model did not receive the expected tool result.");
            delta = new { role = "assistant", content = Reply };
            finish = "stop";
        }
        else
        {
            Require(last.GetProperty("role").GetString() == "user" && ReadText(last.GetProperty("content")) == Prompt,
                "Expected the package gate user prompt.");
            Require(root.GetProperty("tools").EnumerateArray().Any(tool =>
                tool.GetProperty("function").GetProperty("name").GetString() == ToolName),
                "The model was not offered the package gate tool.");
            delta = new
            {
                role = "assistant",
                tool_calls = new[]
                {
                    new { index = 0, id = CallId, type = "function",
                        function = new { name = ToolName, arguments = JsonSerializer.Serialize(new { value = ToolInput }) } }
                }
            };
            finish = "tool_calls";
        }

        byte[] body = Encoding.UTF8.GetBytes(Chunk(delta, null) + Chunk(new { }, finish) + "data: [DONE]\n\n");
        stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        stream.Write(body);
    }

    private static string? ReadText(JsonElement content) => content.ValueKind == JsonValueKind.String
        ? content.GetString()
        : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));

    private static string Chunk(object delta, string? finish) => "data: " + JsonSerializer.Serialize(new
    {
        id = "chatcmpl_package_gate", @object = "chat.completion.chunk", created = 1, model = Model,
        choices = new[] { new { index = 0, delta, finish_reason = finish } }
    }) + "\n\n";

    private static string ReadLine(Stream stream)
    {
        var line = new StringBuilder();
        while (line.Length < 8192)
        {
            int next = stream.ReadByte();
            if (next == '\n')
                return line.ToString().TrimEnd('\r');
            if (next < 0)
                break;
            line.Append((char)next);
        }
        throw new IOException("Incomplete fixture HTTP request header.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    public void Dispose() => _listener.Stop();
}
