using System.Text;

namespace Blazorly.Harness.Core.Receipts;

/// <summary>A copy-paste PR comment version of the receipt. Evidence is summarized, not hidden.</summary>
public static class ReceiptMarkdown
{
    public static string Render(ReceiptView receipt)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Change receipt");
        sb.AppendLine();
        sb.Append("**").Append(receipt.Status switch
        {
            "proven" => "Proven",
            "partial" => "Partially proven",
            "failed" => "Failed",
            _ => "Unverified",
        }).Append("** — ").AppendLine(receipt.Summary);
        sb.AppendLine();
        sb.AppendLine("| Criterion | Status | Evidence |");
        sb.AppendLine("| --- | --- | --- |");
        foreach (var c in receipt.Criteria)
        {
            var evidence = c.EvidenceSeqs.Count > 0 ? string.Join(", ", c.EvidenceSeqs.Select(s => $"#{s}")) : "—";
            if (!string.IsNullOrWhiteSpace(c.Invalidation)) evidence += " · " + c.Invalidation.Replace("|", "\\|");
            sb.Append("| ").Append(c.Id).Append(": ").Append(Escape(c.Text)).Append(" | ")
                .Append(StatusLabel(c.Status)).Append(" | ").Append(evidence).AppendLine(" |");
        }
        if (receipt.Evidence.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Captured evidence");
            foreach (var e in receipt.Evidence.Where(e => e.Kind is "check" or "change").Take(8))
            {
                sb.Append("- ").Append(e.Stale ? "Stale" : e.Passed ? "Passed" : "Failed")
                    .Append(" · ").AppendLine(Escape(e.Title));
                if (!string.IsNullOrWhiteSpace(e.Command)) sb.Append("  `").Append(e.Command.Replace("`", "'")).AppendLine("`");
            }
        }
        if (receipt.CleanVerification is { } clean)
        {
            sb.AppendLine();
            sb.Append("Clean-worktree verification: **")
                .Append(clean.Stale ? "stale" : clean.Passed ? "passed" : "failed")
                .AppendLine("**");
        }
        sb.AppendLine();
        sb.Append("Workspace seal: `").Append(receipt.TreeHash).AppendLine("`");
        return sb.ToString().TrimEnd();
    }

    private static string StatusLabel(string status) => status switch
    {
        "proven" => "Proven",
        "failed" => "Failed",
        "unverified" => "Unverified",
        _ => status,
    };

    private static string Escape(string text) => text.Replace("|", "\\|").Replace("\n", " ");
}
