using System;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FolderTrail;

internal sealed class SessionDiagnostics
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path = Path.Combine(Paths.Data, "session.json");
    private readonly Channel<object> _pending = Channel.CreateBounded<object>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private Task? _writer;

    internal void Queue(object snapshot)
    {
        _pending.Writer.TryWrite(snapshot);
        _writer ??= Task.Run(WriteAsync);
    }

    internal void Complete(object snapshot)
    {
        Queue(snapshot);
        _pending.Writer.Complete();
        _writer!.GetAwaiter().GetResult();
    }

    private async Task WriteAsync()
    {
        await foreach (object snapshot in _pending.Reader.ReadAllAsync())
        {
            try { Paths.WriteAtomic(_path, JsonSerializer.Serialize(snapshot, Json)); }
            catch (Exception error) { Paths.Log("Diagnostics: " + error.Message); }
        }
    }
}
