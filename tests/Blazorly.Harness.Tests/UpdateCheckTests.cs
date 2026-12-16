using System.Net;
using System.Text;
using Blazorly.Harness.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("v0.9.1", "0.9.1")]
    [InlineData("0.9.1", "0.9.1")]
    [InlineData("  v1.2  ", "1.2.0")]
    [InlineData("0.0.0-dev", "0.0.0-pre")]
    [InlineData("2.0.1+sha.abc", "2.0.1")]
    public void Normalize_ParsesCommonStamps(string raw, string canonical)
    {
        Assert.True(AppVersion.TryParse(raw, out var parsed));
        Assert.Equal(canonical, parsed.Canonical);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-version")]
    [InlineData("1.2.3.4.5")]
    public void Normalize_RejectsNonVersions(string? raw)
    {
        Assert.False(AppVersion.TryParse(raw, out _));
    }

    [Theory]
    // latest, current, expected
    [InlineData("v0.9.1", "v0.9.0", true)]
    [InlineData("v0.10.0", "v0.9.1", true)]
    [InlineData("v1.0.0", "v0.9.1", true)]
    [InlineData("v0.9.1", "v0.9.1", false)]
    [InlineData("v0.9.0", "v0.9.1", false)]
    [InlineData("v0.9.1", "0.0.0-dev", true)]
    [InlineData("v0.9.1", "not-a-version", false)]
    [InlineData(null, "v0.9.1", false)]
    public void IsUpdateAvailable_ComparesNumerically(string? latest, string? current, bool expected)
    {
        Assert.Equal(expected, AppVersion.IsUpdateAvailable(current, latest));
    }

    [Fact]
    public void ParseLatestTag_ReadsTagName()
    {
        Assert.Equal("v0.9.1", UpdateService.ParseLatestTag("""{"tag_name":"v0.9.1","name":"x"}"""));
    }

    [Fact]
    public void ParseLatestTag_ReturnsNullWhenMissing()
    {
        Assert.Null(UpdateService.ParseLatestTag("""{"name":"x"}"""));
    }

    [Theory]
    [InlineData("0.1.0", true)]
    [InlineData("v0.1.0", true)]
    [InlineData("0.1.0+sha.abc", true)]
    [InlineData("0.9.1", false)]
    [InlineData("0.0.0-dev", false)]
    [InlineData("not-a-version", false)]
    public void IsPlaceholder_DetectsUnstampedBuildDefault(string? raw, bool expected)
    {
        Assert.Equal(expected, AppVersion.IsPlaceholder(raw));
    }

    [Fact]
    public void ResolveCurrent_MarkerWinsOverEverything()
    {
        Assert.Equal("0.9.1", AppVersion.ResolveCurrent("  0.9.1\n", "0.1.0", () => "v0.9.1"));
    }

    [Fact]
    public void ResolveCurrent_PlaceholderDefersToValidGitTag()
    {
        Assert.Equal("v0.9.1", AppVersion.ResolveCurrent(null, "0.1.0", () => "v0.9.1"));
    }

    [Fact]
    public void ResolveCurrent_PlaceholderKeepsAssemblyWhenGitIsMissingOrGarbage()
    {
        Assert.Equal("0.1.0", AppVersion.ResolveCurrent(null, "0.1.0", () => null));
        Assert.Equal("0.1.0", AppVersion.ResolveCurrent(null, "0.1.0", () => "not-a-version"));
        Assert.Equal("0.1.0", AppVersion.ResolveCurrent(null, "0.1.0", () => throw new InvalidOperationException()));
    }

    [Fact]
    public void ResolveCurrent_StampedAssemblyIgnoresGit()
    {
        Assert.Equal("0.9.0", AppVersion.ResolveCurrent(null, "0.9.0", () => "v0.9.1"));
    }

    [Fact]
    public async Task CheckAsync_SilentAvailable_TransitionsDirectlyAndFiresChanged()
    {
        var factory = new StubHttpClientFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v1.0.0"}""", Encoding.UTF8, "application/json"),
            });
        var service = new UpdateService(factory, () => "0.9.0", () => "v0.9.0");
        var states = new List<UpdateService.State>();
        service.Changed += () => states.Add(service.Current);

        await service.CheckAsync(silent: true);

        Assert.Equal(UpdateService.State.Available, service.Current);
        Assert.Equal("v1.0.0", service.LatestVersion);
        Assert.Single(states);
        Assert.Equal(UpdateService.State.Available, states[0]);
    }

    [Fact]
    public async Task CheckAsync_SilentFailure_PreservesPriorStateWhileExplicitFailureReportsFailed()
    {
        var shouldFail = false;
        var factory = new StubHttpClientFactory(_ =>
        {
            if (shouldFail)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v1.0.0"}""", Encoding.UTF8, "application/json"),
            };
        });
        var service = new UpdateService(factory, () => "0.9.0", () => "v0.9.0");
        await service.CheckAsync(silent: true);
        Assert.Equal(UpdateService.State.Available, service.Current);

        var changeCount = 0;
        service.Changed += () => changeCount++;
        shouldFail = true;

        await service.CheckAsync(silent: true);
        Assert.Equal(UpdateService.State.Available, service.Current);
        Assert.Equal("v1.0.0", service.LatestVersion);
        Assert.Equal(0, changeCount);

        await service.CheckAsync(silent: false);
        Assert.Equal(UpdateService.State.Failed, service.Current);
        Assert.True(changeCount >= 1);
    }

    [Fact]
    public async Task StartBackgroundChecks_RunsInitialCheckAndCancelsCleanly()
    {
        var factory = new StubHttpClientFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v2.0.0"}""", Encoding.UTF8, "application/json"),
            });
        var service = new UpdateService(factory, () => "1.0.0", () => "v1.0.0");
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += () =>
        {
            if (service.Current == UpdateService.State.Available)
                updated.TrySetResult();
        };

        using var cts = new CancellationTokenSource();
        service.StartBackgroundChecks(cts.Token, initialDelay: TimeSpan.FromMilliseconds(10), interval: TimeSpan.FromHours(1));

        await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateService.State.Available, service.Current);
        Assert.Equal("v2.0.0", service.LatestVersion);
        cts.Cancel();
    }

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(handler));

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(handler(request));
        }
    }
}
