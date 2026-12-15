using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace Ferah;

public sealed record CareStep(string? Step, int? Percent, string? Finished = null, bool Ok = true);

public static class HelperPipe
{
    static StreamWriter? _out;

    static string NameOf(Guid id) => "Ferah-" + id.ToString("N");

    public static async Task ListenAsync(Guid id, IProgress<CareStep> progress, CancellationToken cancel)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(NameOf(id), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync(cancel);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            while (await reader.ReadLineAsync(cancel) is { } line)
            {
                var p = line.Split('\t');
                if (p is ["adim", var step]) progress.Report(new(step, null));
                else if (p is ["yuzde", var n] && int.TryParse(n, out var percent)) progress.Report(new(null, Math.Clamp(percent, 0, 100)));
                else if (p is ["bitti", var done, var ok]) progress.Report(new(null, null, done, ok == "1"));
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException) { }
    }

    public static void Connect(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        try
        {
            var pipe = new NamedPipeClientStream(".", NameOf(guid), PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(2000);
            _out = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    static void Send(string line)
    {
        try { _out?.WriteLine(line); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { _out = null; }
    }

    public static void Step(string name) => Send("adim\t" + name);
    public static void Percent(int value) => Send("yuzde\t" + value);
    public static void Finished(string name, bool ok) => Send($"bitti\t{name}\t{(ok ? 1 : 0)}");
}
