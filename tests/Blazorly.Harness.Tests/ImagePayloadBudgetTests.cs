using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Attachments;
using Blazorly.Harness.Core.Compaction;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>Image bytes, not just image count, can push a request past a provider's request-body
/// cap while the token window is nowhere near compaction. The active context must drop the
/// oldest images in place and keep the newest ones, without deleting the transcript.</summary>
public class ImageByteBudgetTests
{
    private static Message ImageMessage(string attachmentId)
        => Message.CreateUser([new TextBlock("inspect this image"), new ImageBlock(attachmentId, "image/png")]);

    private static async Task<string> SaveImageAsync(
        AttachmentService attachments, string sessionId, int rawBytes)
    {
        var bytes = new byte[rawBytes];
        Random.Shared.NextBytes(bytes);
        return await attachments.SaveAsync(sessionId, bytes, "image/png");
    }

    [Fact]
    public async Task PreRequestGuard_PrunesOldestImagesByEncodedBytes()
    {
        var requestedImageCounts = new List<int>();
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-imgbytes-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            await using var harness = TestHarness.Create(options =>
            {
                Assert.NotEqual("compaction", options.Purpose);
                requestedImageCounts.Add(options.Messages.Sum(m => m.Content.OfType<ImageBlock>().Count()));
                return Scripted.Text("done");
            });
            var attachments = AttachmentService.Mount(harness.Ctx, dir);
            var agent = harness.CreateAgent();
            CompactionService.Mount(harness.Ctx, new CompactionOptions
            {
                ContextWindowTokens = 1_000_000,
                MaxImagesPerRequest = 50,
                // 5 images × 3 raw bytes = 20 base64 bytes; prune until <= 12 (16 - 4 buffer).
                MaxImageBytesPerRequest = 16,
                ImageBytePruneBuffer = 4,
            });

            for (var i = 0; i < 5; i++)
            {
                var id = await SaveImageAsync(attachments, agent.Session.Id, 3);
                agent.Session.Append(SessionEventTypes.UserMessage, ImageMessage(id),
                    new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
            }

            agent.Followup(Message.CreateUserText("go"));
            await agent.WhenIdleAsync();

            Assert.Equal([3], requestedImageCounts);
            var prune = Assert.Single(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionImagePrune);
            Assert.Equal(2, prune.Data.GetProperty("prunedImages").GetInt32());
            Assert.Equal(8, prune.Data.GetProperty("prunedImageBytes").GetInt64());
            Assert.Equal("image-bytes", prune.Data.GetProperty("reason").GetString());
            Assert.Equal(16, prune.Data.GetProperty("maxImageBytesPerRequest").GetInt64());
            Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionSummary);

            var placeholders = agent.Session.DeriveMessages()
                .SelectMany(m => m.Content.OfType<TextBlock>())
                .Select(b => b.Text).Where(t => t.Contains("Image omitted", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, placeholders.Count);
            // The user transcript still has every original image.
            Assert.Equal(5, agent.Session.Events
                .Where(e => e.Type == SessionEventTypes.UserMessage)
                .Sum(e => SessionEventRead.MessageOf(e).Content.OfType<ImageBlock>().Count()));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PreRequestGuard_AtExactByteLimit_DoesNotPrune()
    {
        var requestedImageCounts = new List<int>();
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-imgbytes-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            await using var harness = TestHarness.Create(options =>
            {
                requestedImageCounts.Add(options.Messages.Sum(m => m.Content.OfType<ImageBlock>().Count()));
                return Scripted.Text("done");
            });
            var attachments = AttachmentService.Mount(harness.Ctx, dir);
            var agent = harness.CreateAgent();
            CompactionService.Mount(harness.Ctx, new CompactionOptions
            {
                ContextWindowTokens = 1_000_000,
                MaxImageBytesPerRequest = 16,
                ImageBytePruneBuffer = 4,
            });
            for (var i = 0; i < 4; i++)
            {
                var id = await SaveImageAsync(attachments, agent.Session.Id, 3); // 4 base64 bytes each
                agent.Session.Append(SessionEventTypes.UserMessage, ImageMessage(id),
                    new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
            }
            agent.Followup(Message.CreateUserText("go"));
            await agent.WhenIdleAsync();

            Assert.Equal([4], requestedImageCounts);
            Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionImagePrune);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}

public class PayloadTooLargeRecoveryTests
{
    [Fact]
    public async Task Provider413_PrunesImagesAndRetries()
    {
        var requestedImageCounts = new List<int>();
        var attempts = 0;
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-img413-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            await using var harness = TestHarness.Create(options =>
            {
                requestedImageCounts.Add(options.Messages.Sum(m => m.Content.OfType<ImageBlock>().Count()));
                attempts++;
                return attempts == 1
                    ? Scripted.Error(LlmErrorCodes.PayloadTooLarge,
                        "provider rejected request (413: Request body exceeds the 20 MB limit.)")
                    : Scripted.Text("recovered after image prune");
            });
            var attachments = AttachmentService.Mount(harness.Ctx, dir);
            CompactionService.Mount(harness.Ctx, new CompactionOptions
            {
                ContextWindowTokens = 1_000_000,
                // Proactive budget starts high enough that the 413 path, not pre-step pruning,
                // is what recovers this request.
                MaxImageBytesPerRequest = 64L * 1024 * 1024,
            });
            var agent = harness.CreateAgent();
            for (var i = 0; i < 5; i++)
            {
                var bytes = new byte[1_500_000];
                Random.Shared.NextBytes(bytes);
                var id = await attachments.SaveAsync(agent.Session.Id, bytes, "image/png");
                agent.Session.Append(SessionEventTypes.UserMessage,
                    Message.CreateUser([new TextBlock("frame"), new ImageBlock(id, "image/png")]),
                    new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
            }

            agent.Followup(Message.CreateUserText("continue"));
            await agent.WhenIdleAsync();

            Assert.Equal([5, 2], requestedImageCounts);
            var prune = Assert.Single(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionImagePrune);
            Assert.Equal("payload-too-large", prune.Data.GetProperty("reason").GetString());
            Assert.Equal(3, prune.Data.GetProperty("prunedImages").GetInt32());
            var last = agent.Session.Events.Last(e => e.Type == SessionEventTypes.AssistantMessage);
            Assert.Contains("recovered after image prune",
                SessionEventRead.AssistantMessageOf(last).Message.FlattenText());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}

public class PayloadTooLargeClassificationTests
{
    [Fact]
    public void Http413_IsPayloadTooLarge_NotContextWindowOrBadParameter()
    {
        var failure = OpenAiCompatibleAdapter.ClassifyHttp(413,
            """{"detail":"Request body exceeds the 20 MB limit."}""").Failure;
        Assert.Equal(LlmErrorCodes.PayloadTooLarge, failure.Code);
        Assert.Equal(413, failure.Status);
    }

    [Fact]
    public void PayloadTooLargeHint_DoesNotBlameReasoningOrMaxOutput()
    {
        var text = AgentDriver.WithInvalidRequestHint(
            "provider rejected request (413: Request body exceeds the 20 MB limit.)",
            new AgentOptions("Az-Ofc", "gpt-6.3-astra", 128000, "max"));
        Assert.Contains("byte limit", text);
        Assert.Contains("images", text);
        Assert.DoesNotContain("reasoning effort 'max'", text);
        Assert.DoesNotContain("max_tokens 128000", text);
    }
}
