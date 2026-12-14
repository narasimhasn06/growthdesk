using System.Threading.Channels;
using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace GrowthDesk.Shared.Logging;

public sealed class DbErrorSink<TDb> : ILogEventSink where TDb : DbContext
{
    private readonly IServiceProvider _services;
    private readonly string _service;
    private readonly Channel<ErrorLogEntry> _queue = Channel.CreateBounded<ErrorLogEntry>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public DbErrorSink(IServiceProvider services, string service)
    {
        _services = services;
        _service = service;
        _ = Task.Run(DrainAsync);
    }

    public void Emit(LogEvent e)
    {
        if (e.Level < LogEventLevel.Error) return;
        var source = Text(e, "SourceContext");
        if (source is not null && (source.StartsWith("Microsoft.EntityFrameworkCore") || source.StartsWith("Npgsql")
                                   || source.StartsWith("Microsoft.Data.SqlClient"))) return;

        _queue.Writer.TryWrite(new ErrorLogEntry
        {
            At = e.Timestamp.UtcDateTime,
            Service = _service,
            Level = e.Level.ToString(),
            Message = Cut(e.RenderMessage(), 4000),
            Exception = e.Exception?.ToString(),
            CorrelationId = Text(e, "CorrelationId"),
            SourceContext = source
        });
    }

    private async Task DrainAsync()
    {
        await foreach (var entry in _queue.Reader.ReadAllAsync())
        {
            try
            {
                await using var scope = _services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TDb>();
                db.Set<ErrorLogEntry>().Add(entry);
                await db.SaveChangesAsync();
            }
            catch { /* logging must never crash the app; the console still has the error */ }
        }
    }

    private static string? Text(LogEvent e, string name) =>
        e.Properties.TryGetValue(name, out var v) ? v.ToString().Trim('"') : null;

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}