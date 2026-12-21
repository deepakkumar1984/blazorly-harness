using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Compaction;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Blazorly.Harness.Tools;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>A provider image-count cap is separate from the token window: token pressure can
/// sit far below the compaction threshold while the next request still gets a hard 400.
/// The pre-request guard must reduce the active image blocks without touching the transcript.</summary>
public class ImageBudgetTests
{
    private static Message ImageMessage(string id, string text = "inspect this image")
        => Message.CreateUser([new TextBlock(text), new ImageBlock(id, "image/png")]);

    [Fact]
    public async Task PreRequestGuard_PrunesOldestImagesBeforeTheModelSeesThem()
    {
        var requestedImageCounts = new List<int>();
        await using var harness = TestHarness.Create(options =>
        {
            Assert.NotEqual("compaction", options.Purpose);
            requestedImageCounts.Add(options.Messages.Sum(m => m.Content.OfType<ImageBlock>().Count()));
            return Scripted.Text("done");
        });
        CompactionService.Mount(harness.Ctx, new CompactionOptions
        {
            ContextWindowTokens = 1_000_000,
            MaxImagesPerRequest = 4,
            ImagePruneBuffer = 1, // total over 4 is trimmed to 3
        });
        var agent = harness.CreateAgent();
        for (var i = 0; i < 4; i++)
        {
            agent.Session.Append(SessionEventTypes.UserMessage, ImageMessage($"att_old{i}"),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        }

        // A deferred screenshot belongs to this step, so the limit must count the newly
        // claimed image as well as the four already on the surface (five total).
        agent.Followup(ImageMessage("att_new"));
        await agent.WhenIdleAsync();

        Assert.Equal([3], requestedImageCounts);
        Assert.Equal(3, agent.Session.DeriveMessages().Sum(m => m.Content.OfType<ImageBlock>().Count()));
        var placeholders = agent.Session.DeriveMessages()
            .SelectMany(m => m.Content.OfType<TextBlock>())
            .Select(b => b.Text).Where(t => t.Contains("Image omitted", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, placeholders.Count);
        Assert.Contains("att_old0", placeholders[0]);
        Assert.Contains("att_old1", placeholders[1]);
        Assert.Contains(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionImagePrune
            && e.Data.GetProperty("prunedImages").GetInt32() == 2);
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionSummary);
        // The active replacement is bookkeeping; the user's original transcript stays intact.
        Assert.Contains(agent.Session.Events, e => e.Type == SessionEventTypes.UserMessage
            && e.SurfaceOp is SurfaceOp.Append && e.Data.GetProperty("content").GetRawText().Contains("att_old0"));
    }

    [Fact]
    public async Task AtTheLimit_NoImagePruneHappens()
    {
        var imageCount = -1;
        await using var harness = TestHarness.Create(options =>
        {
            imageCount = options.Messages.Sum(m => m.Content.OfType<ImageBlock>().Count());
            return Scripted.Text("done");
        });
        CompactionService.Mount(harness.Ctx, new CompactionOptions
        {
            ContextWindowTokens = 1_000_000,
            MaxImagesPerRequest = 4,
            ImagePruneBuffer = 1,
        });
        var agent = harness.CreateAgent();
        for (var i = 0; i < 3; i++)
        {
            agent.Session.Append(SessionEventTypes.UserMessage, ImageMessage($"att_{i}"),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        }
        agent.Followup(ImageMessage("att_last"));
        await agent.WhenIdleAsync();

        Assert.Equal(4, imageCount);
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionImagePrune);
    }
}

/// <summary>`/name request` is a direct skill invocation in DSH and now in Blazorly too: the
/// pre-step listener deterministically appends the installed skill's instructions, rather than
/// depending on the model deciding to call the skill tool.</summary>
public class SkillGestureTests
{
    private static string WriteSkill(string root, string name, string description, string body)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {description}\n---\n\n{body}");
        return root;
    }

    [Fact]
    public async Task UserSlashGesture_InjectsTheSkillBodyIntoThatStep()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skillgesture-" + Guid.NewGuid().ToString("N"));
        WriteSkill(root, "crew-audit", "audit the crew interface", "CREW-CHECKLIST-MARKER: inspect every row.");
        try
        {
            string? requestText = null;
            await using var harness = TestHarness.Create(options =>
            {
                requestText = string.Join("\n", options.Messages.Select(m => m.FlattenText()));
                return Scripted.Text("audited");
            });
            new SkillPlugin(new SkillsService(root)).Apply(harness.Ctx);
            var agent = harness.CreateAgent();

            agent.Followup(Message.CreateUserText("/crew-audit audit the crew interface"));
            await agent.WhenIdleAsync();

            var injectedEvent = Assert.Single(agent.Session.Events, e =>
                e.Type == SessionEventTypes.UserMessage
                && SessionEventRead.MessageOf(e).Source is { Kind: "plugin", Plugin: "skill-invocation" });
            var injected = SessionEventRead.MessageOf(injectedEvent);
            Assert.Contains("CREW-CHECKLIST-MARKER", injected.FlattenText());
            Assert.Contains("skill_content name=\"crew-audit\"", injected.FlattenText());
            Assert.NotNull(requestText);
            Assert.Contains("CREW-CHECKLIST-MARKER", requestText);
            Assert.Contains("/crew-audit audit the crew interface", requestText);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NonSkillSlashes_DoNotInjectAnything()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skillgesture-" + Guid.NewGuid().ToString("N"));
        WriteSkill(root, "crew-audit", "audit the crew interface", "CREW-CHECKLIST-MARKER");
        try
        {
            await using var harness = TestHarness.Create(_ => Scripted.Text("done"));
            new SkillPlugin(new SkillsService(root)).Apply(harness.Ctx);
            var agent = harness.CreateAgent();

            agent.Followup(Message.CreateUserText("Look in /usr/bin and /help; 5/8 is not a command."));
            await agent.WhenIdleAsync();

            Assert.DoesNotContain(agent.Session.Events.Where(e => e.Type == SessionEventTypes.UserMessage)
                .Select(SessionEventRead.MessageOf), m => m.Source.Plugin == "skill-invocation");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

[Collection("BlazorlyHome")]
public class SkillSlashCommandTests : BootstrapperTestBase
{
    [Fact]
    public async Task InstalledSkillName_IsAWorkingSlashCommand()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skillslash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "impeccable"));
        File.WriteAllText(Path.Combine(root, "impeccable", "SKILL.md"),
            "---\nname: impeccable\ndescription: audit interfaces\n---\n\nIMPECCABLE-SKILL-MARKER: audit the crew interface carefully.");
        try
        {
            using var llm = new FakeOpenAiServer();
            ScriptedSettings.WriteFakeRoute(Home, llm.BaseUrl);
            var bootstrapper = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: Home, SkillRoots: [root]));
            await bootstrapper.StartAsync(CancellationToken.None);
            try
            {
                bootstrapper.Workspaces.Ensure(Home);
                var facade = new SessionFacade(bootstrapper, new UiEventBroker());
                var session = facade.CreateSession();

                var outcome = await facade.TryCommandAsync(session.Id, "/impeccable audit the crew interface");
                Assert.NotNull(outcome);
                Assert.True(outcome!.Ok, outcome.Text);
                Assert.Contains("impeccable skill started", outcome.Text);
                Assert.Contains("audit the crew interface", outcome.Text);

                for (var i = 0; i < 200 && session.Events.All(e => e.Type != SessionEventTypes.TurnEnd); i++)
                    await Task.Delay(50);
                Assert.Contains(session.Events, e => e.Type == SessionEventTypes.TurnEnd);
                Assert.Contains("IMPECCABLE-SKILL-MARKER", llm.LastRequestBody ?? "");
                Assert.Contains("audit the crew interface", llm.LastRequestBody ?? "");

                var injectionEvent = Assert.Single(session.Events, e =>
                    e.Type == SessionEventTypes.UserMessage
                    && SessionEventRead.MessageOf(e).Source.Plugin == "skill-invocation");
                var injection = SessionEventRead.MessageOf(injectionEvent);
                Assert.Contains("IMPECCABLE-SKILL-MARKER", injection.FlattenText());

                // The user's literal line is a normal user message after the recorded command card.
                Assert.Contains(session.Events.Where(e => e.Type == SessionEventTypes.UserMessage)
                    .Select(SessionEventRead.MessageOf),
                    m => m.Source.Kind == "user" && m.FlattenText().Contains("/impeccable audit the crew interface"));
                var command = Assert.Single(session.Events, e => e.Type == SessionEventTypes.CommandRun);
                Assert.Equal("/impeccable", command.Data.GetProperty("name").GetString());
            }
            finally
            {
                await bootstrapper.DisposeAsync();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SkillSlashCommand_RejectsWhenNoModelRouteIsConfigured()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skillslash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "impeccable"));
        File.WriteAllText(Path.Combine(root, "impeccable", "SKILL.md"),
            "---\nname: impeccable\ndescription: audit interfaces\n---\n\nIMPECCABLE-SKILL-MARKER");
        try
        {
            var bootstrapper = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: Home, SkillRoots: [root]));
            await bootstrapper.StartAsync(CancellationToken.None);
            try
            {
                bootstrapper.Workspaces.Ensure(Home);
                var facade = new SessionFacade(bootstrapper, new UiEventBroker());
                var session = facade.CreateSession();

                var outcome = await facade.TryCommandAsync(session.Id, "/impeccable audit");
                Assert.NotNull(outcome);
                Assert.False(outcome!.Ok);
                Assert.Contains("no model route configured", outcome.Text);
                Assert.DoesNotContain(session.Events, e => e.Type == SessionEventTypes.TurnStart);
            }
            finally
            {
                await bootstrapper.DisposeAsync();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public class ImageLimitHintTests
{
    [Fact]
    public void ProviderImageLimit_DoesNotBlameReasoningOrMaxOutput()
    {
        const string message = "provider rejected request (400: Exceeded maximum number of images (50) allowed in the request. (param: input))";
        var text = AgentDriver.WithInvalidRequestHint(message,
            new AgentOptions("Az-Ofc", "gpt-6.3-astra", 128000, "xhigh"));
        Assert.Contains("more image attachments", text);
        Assert.Contains("/compact", text);
        Assert.DoesNotContain("reasoning effort 'xhigh'", text);
        Assert.DoesNotContain("max_tokens 128000", text);
    }
}
