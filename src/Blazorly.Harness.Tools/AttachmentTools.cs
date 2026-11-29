using Blazorly.Harness.Core.Attachments;
using Blazorly.Harness.Kernel;

namespace Blazorly.Harness.Tools;

/// <summary>Mounts the attachment store (image reads are handled natively by the read tool).</summary>
public sealed class AttachmentPlugin : HarnessPlugin
{
    public AttachmentPlugin() : this(null) { }

    public AttachmentPlugin(string? rootDir) => RootDir = rootDir;

    public override string Name => "attachments";
    public override string[] Inject { get; } = [];

    public string? RootDir { get; }
    public AttachmentService? Service { get; private set; }

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        Service = ctx.TryGet<AttachmentService>(AttachmentService.ServiceKey) ?? AttachmentService.Mount(ctx, RootDir);
        return Task.CompletedTask;
    }
}
