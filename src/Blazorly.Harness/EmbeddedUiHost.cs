using Blazorly.Harness.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Blazorly.Harness;

/// <summary>
/// Starts the existing API composition on an ephemeral loopback port for an in-process client
/// such as the terminal UI. It uses the same workspace registry, session store, permissions,
/// model routes, interactions, and slash command plane as the browser UI, without opening a
/// browser or exposing the listener beyond this machine.
/// </summary>
public sealed class EmbeddedUiHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private EmbeddedUiHost(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    public string BaseUrl { get; }

    public static async Task<EmbeddedUiHost> StartAsync(CancellationToken ct = default)
    {
        var uiArgs = new UiArgs(
            Port: 0,
            NoOpen: true,
            PortExplicit: true,
            Host: "127.0.0.1",
            HostExplicit: true);
        var remoteStore = new RemoteAccessStore();
        var gate = new UiAccessGate(null, remoteStore);
        var app = await UiHost.BuildAppAsync(
            [], uiArgs, gate, remoteStore, enableAutoUpdateCheck: false, preloadSessions: false);

        try
        {
            await app.StartAsync(ct);
            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()?.Addresses;
            var address = addresses?.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                ?? app.Urls.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(address))
                throw new InvalidOperationException("embedded UI host started without a bound address");
            return new EmbeddedUiHost(app, address.TrimEnd('/'));
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _app.StopAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutdown is best-effort; the harness cancels active agents on ApplicationStopping.
        }

        await _app.DisposeAsync();
    }
}
