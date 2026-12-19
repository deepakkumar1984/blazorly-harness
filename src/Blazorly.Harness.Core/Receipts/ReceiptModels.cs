using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Receipts;

/// <summary>Log-only event types owned by the Change Receipts feature.</summary>
public static class ReceiptEventTypes
{
    public const string Contract = "receipt/contract";
    public const string Evidence = "receipt/evidence";
    public const string Attestation = "receipt/attestation";
    public const string CleanVerify = "receipt/clean-verify";
}

public sealed record AcceptanceCriterion(string Id, string Text);

/// <summary>The checkable outcomes a task is judged against. Appended by the user or the agent.</summary>
public sealed record AcceptanceContractPayload(
    IReadOnlyList<AcceptanceCriterion> Criteria,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> NonGoals,
    string Source,
    int Turn = 0);

/// <summary>
/// Runtime-captured evidence for one tool result. Evidence is never supplied by the model:
/// the harness records the command, exit code, tree fingerprint and source event.
/// </summary>
public sealed record ReceiptEvidencePayload(
    string Id,
    string Kind,
    string Title,
    string? Command,
    int? ExitCode,
    bool Passed,
    string Summary,
    string? Detail,
    int SourceSeq,
    int Turn,
    int Step,
    long CapturedAt,
    string TreeHash,
    IReadOnlyList<string> Files);

/// <summary>An agent claim that a criterion is satisfied by specific evidence events.</summary>
public sealed record ReceiptAttestationPayload(
    string CriterionId,
    string Status,
    IReadOnlyList<int> EvidenceSeqs,
    string? Note,
    string TreeHash,
    int Turn,
    long AttestedAt);

public sealed record ReceiptVerifyResult(string Command, int? ExitCode, bool Passed, string Output, long DurationMs);

public sealed record ReceiptCleanVerifyPayload(
    string Id,
    string TreeHash,
    bool Passed,
    IReadOnlyList<ReceiptVerifyResult> Results,
    long StartedAt,
    long DurationMs,
    string? Commit = null,
    string? Error = null);

public sealed record ReceiptCriterionView(
    string Id,
    string Text,
    string Status,
    string? ClaimedStatus,
    string? Note,
    IReadOnlyList<int> EvidenceSeqs,
    string? Invalidation);

public sealed record ReceiptEvidenceView(
    int Seq,
    string Id,
    string Kind,
    string Title,
    string? Command,
    int? ExitCode,
    bool Passed,
    string Summary,
    string? Detail,
    int SourceSeq,
    int Turn,
    int Step,
    long CapturedAt,
    bool Stale,
    IReadOnlyList<string> Files);

public sealed record ReceiptCleanVerifyView(
    string Id,
    bool Passed,
    IReadOnlyList<ReceiptVerifyResult> Results,
    long StartedAt,
    long DurationMs,
    string? Commit,
    string? Error,
    bool Stale);

/// <summary>Everything the UI needs to render the change receipt for a session.</summary>
public sealed record ReceiptView(
    string SessionId,
    string Status,
    string ContractSource,
    IReadOnlyList<ReceiptCriterionView> Criteria,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> NonGoals,
    IReadOnlyList<ReceiptEvidenceView> Evidence,
    ReceiptCleanVerifyView? CleanVerification,
    string TreeHash,
    long GeneratedAt,
    int ContractSeq,
    string? Prompt,
    string? Summary);

public static class ReceiptJson
{
    public static ReceiptEvidencePayload Evidence(SessionEvent e)
        => SessionJson.FromElement<ReceiptEvidencePayload>(e.Data);

    public static AcceptanceContractPayload Contract(SessionEvent e)
        => SessionJson.FromElement<AcceptanceContractPayload>(e.Data);

    public static ReceiptAttestationPayload Attestation(SessionEvent e)
        => SessionJson.FromElement<ReceiptAttestationPayload>(e.Data);

    public static ReceiptCleanVerifyPayload CleanVerify(SessionEvent e)
        => SessionJson.FromElement<ReceiptCleanVerifyPayload>(e.Data);
}

public static class ReceiptContractFactory
{
    public const int MaxCriteria = 12;

    public static IReadOnlyList<AcceptanceCriterion> Normalize(IEnumerable<string>? criteria)
    {
        var cleaned = new List<string>();
        foreach (var raw in criteria ?? [])
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0) continue;
            if (text.Length > 500) text = text[..500];
            if (!cleaned.Contains(text, StringComparer.Ordinal)) cleaned.Add(text);
            if (cleaned.Count == MaxCriteria) break;
        }
        return cleaned.Select((text, i) => new AcceptanceCriterion($"c{i + 1}", text)).ToList();
    }

    /// <summary>
    /// Builds a lightweight default contract without spending a model call. Numbered or
    /// bulleted prompt lines become criteria; otherwise the ask itself is the single criterion.
    /// </summary>
    public static AcceptanceContractPayload FromPrompt(string prompt)
    {
        prompt = (prompt ?? "").Trim();
        var bullets = new List<string>();
        foreach (var raw in prompt.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 6) continue;
            var stripped = System.Text.RegularExpressions.Regex.Replace(
                line, @"^(?:[-*•]|\d+[.)])\s+", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (!ReferenceEquals(stripped, line) || line.StartsWith('-') || line.StartsWith('*'))
            {
                if (stripped.Length >= 6) bullets.Add(stripped);
            }
        }
        if (bullets.Count >= 2)
        {
            return new AcceptanceContractPayload(
                Normalize(bullets), ["Criteria were inferred from the request checklist."], [], "prompt");
        }
        var one = prompt.Length == 0
            ? "The requested outcome is implemented and verified."
            : prompt.Length > 500 ? prompt[..500] : prompt;
        return new AcceptanceContractPayload(
            [new AcceptanceCriterion("c1", one)],
            ["Inferred from the request. Edit the criteria when the request needs sharper acceptance checks."],
            [], "prompt");
    }

    public static string? LatestUserPrompt(IReadOnlyList<SessionEvent> events)
    {
        for (var i = events.Count - 1; i >= 0; i--)
        {
            var e = events[i];
            if (e.Type != SessionEventTypes.UserMessage) continue;
            try
            {
                var message = SessionEventRead.MessageOf(e);
                if (message.Role != "user" || message.Source.Kind != "user") continue;
                var text = message.FlattenText().Trim();
                if (text.Length > 0) return text;
            }
            catch
            {
                // Tolerate malformed historical messages: receipts are advisory views.
            }
        }
        return null;
    }
}

public static class ReceiptEvidenceClassifier
{
    private static readonly HashSet<string> CheckTokens = new(StringComparer.Ordinal)
    {
        "test", "tests", "build", "lint", "typecheck", "tsc", "check", "pytest", "vitest",
        "jest", "compile", "verify",
    };

    public static string KindOf(string toolName, string? command)
    {
        if (toolName is "write" or "edit") return "change";
        if (toolName is "bash" or "run_code")
        {
            // Tokenize instead of substring matching: `git checkout` is not a check.
            var tokens = System.Text.RegularExpressions.Regex.Matches(
                (command ?? "").ToLowerInvariant(), "[a-z][a-z0-9_-]*");
            if (tokens.Any(m => CheckTokens.Contains(m.Value))) return "check";
            return "command";
        }
        return "tool";
    }

    public static bool LooksLikeCheck(string toolName, string? command)
        => KindOf(toolName, command) == "check";
}
