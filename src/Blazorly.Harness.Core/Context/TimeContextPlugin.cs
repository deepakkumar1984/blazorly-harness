using System.Collections.Concurrent;
using Blazorly.Harness.Kernel;

namespace Blazorly.Harness.Core.Context;

/// <summary>
/// Injects the current wall-clock time into the runtime-context snapshot (order 10, before
/// project instructions). Anchored per session for up to an hour so multi-step turns never
/// churn synthetic maintenance messages every 60 seconds.
/// </summary>
public sealed class TimeContextPlugin : HarnessPlugin
{
    private static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromHours(1);
    private readonly TimeSpan _refreshInterval;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _anchored = new(StringComparer.Ordinal);

    public TimeContextPlugin() : this(null) { }

    public TimeContextPlugin(TimeSpan? refreshInterval) => _refreshInterval = refreshInterval ?? DefaultRefreshInterval;

    public override string Name => "time";
    public override string[] Inject { get; } = [SystemPrompt.SystemPromptService.ServiceKey];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var prompt = ctx.Get<SystemPrompt.SystemPromptService>(SystemPrompt.SystemPromptService.ServiceKey);
        var registration = prompt.RegisterContext("time", 10, context =>
        {
            if (context.Agent is null) return Render();
            var now = DateTimeOffset.Now;
            var anchored = _anchored.AddOrUpdate(
                context.Agent.Id,
                _ => now,
                (_, previous) => now - previous >= _refreshInterval ? now : previous);
            return Render(anchored);
        });
        ctx.Effect(registration.Dispose);
        return Task.CompletedTask;
    }

    public static string Render(DateTimeOffset? now = null)
    {
        var t = now ?? DateTimeOffset.Now;
        return $"Current time: {t:yyyy-MM-dd (ddd) HH:mm} local ({t.Offset:hh\\:mm} UTC offset); "
            + $"{t.UtcDateTime:yyyy-MM-dd HH:mm} UTC";
    }
}
