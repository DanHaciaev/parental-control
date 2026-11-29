using System.IO.Pipes;
using NestKidCommon;

namespace NestKidGate;

/// <summary>One request/response over the service's pipe (GateProtocol). Any failure reads as
/// "still closed" — the gate never opens itself because the service didn't answer.</summary>
internal static class GateClient
{
    public static async Task<GateStatus?> SendAsync(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", GateProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(cts.Token);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var reader = new StreamReader(pipe);
            await writer.WriteLineAsync(command);
            var line = await reader.ReadLineAsync(cts.Token);
            return line == null ? null : GateStatus.FromJson(line);
        }
        catch
        {
            return null;
        }
    }
}
