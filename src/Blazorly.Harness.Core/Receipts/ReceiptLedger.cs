using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Receipts;

public sealed record ResolvedContract(AcceptanceContractPayload Payload, int Seq, bool IsDefault);

/// <summary>Read/write helpers over receipt events. All state lives in the durable session log.</summary>
public static class ReceiptLedger
{
    public static ResolvedContract ResolveContract(Session session)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Type != ReceiptEventTypes.Contract) continue;
            try
            {
                return new ResolvedContract(ReceiptJson.Contract(e), e.Seq, false);
            }
            catch
            {
                // Keep scanning for an older readable contract.
            }
        }
        var prompt = ReceiptContractFactory.LatestUserPrompt(session.Events) ?? "";
        return new ResolvedContract(ReceiptContractFactory.FromPrompt(prompt), 0, true);
    }

    public static SessionEvent AppendContract(
        Session session,
        IEnumerable<string>? criteria,
        IEnumerable<string>? assumptions,
        IEnumerable<string>? nonGoals,
        string source,
        int turn = 0)
    {
        var normalized = ReceiptContractFactory.Normalize(criteria);
        if (normalized.Count == 0)
            normalized = [new AcceptanceCriterion("c1", "The requested outcome is implemented and verified.")];
        var payload = new AcceptanceContractPayload(
            normalized,
            Clean(assumptions),
            Clean(nonGoals),
            source,
            turn);
        return session.Append(ReceiptEventTypes.Contract, payload, new Session.AppendOptions(Ignorable: true));
    }

    public static SessionEvent AppendAttestation(
        Session session,
        string criterionId,
        string status,
        IReadOnlyList<int> evidenceSeqs,
        string? note,
        string treeHash,
        int turn = 0)
    {
        var contract = ResolveContract(session).Payload;
        if (!contract.Criteria.Any(c => c.Id == criterionId))
            throw new InvalidOperationException($"Criterion '{criterionId}' is not in the current acceptance contract.");
        if (status is not ("proven" or "failed" or "unverified"))
            throw new ArgumentException("status must be proven, failed, or unverified");
        if (status == "proven" && evidenceSeqs.Count == 0)
            throw new ArgumentException("A proven criterion requires at least one evidence event.");
        var payload = new ReceiptAttestationPayload(
            criterionId,
            status,
            evidenceSeqs.Distinct().Take(24).ToList(),
            Truncate(note, 600),
            treeHash,
            turn,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return session.Append(ReceiptEventTypes.Attestation, payload, new Session.AppendOptions(Ignorable: true));
    }

    public static IReadOnlyList<(SessionEvent Event, ReceiptEvidencePayload Payload)> Evidence(Session session, int afterSeq = -1)
    {
        var events = session.Events;
        var list = new List<(SessionEvent, ReceiptEvidencePayload)>();
        foreach (var e in events)
        {
            if (e.Seq <= afterSeq || e.Type != ReceiptEventTypes.Evidence) continue;
            try { list.Add((e, ReceiptJson.Evidence(e))); }
            catch { /* malformed legacy plugin event */ }
        }
        return list;
    }

    public static SessionEvent? LatestAttestation(Session session, string criterionId, int afterSeq)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Seq <= afterSeq || e.Type != ReceiptEventTypes.Attestation) continue;
            try
            {
                if (ReceiptJson.Attestation(e).CriterionId == criterionId) return e;
            }
            catch { /* ignore malformed */ }
        }
        return null;
    }

    public static SessionEvent? LatestCleanVerify(Session session, int afterSeq)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Seq > afterSeq && e.Type == ReceiptEventTypes.CleanVerify) return e;
        }
        return null;
    }

    private static List<string> Clean(IEnumerable<string>? values)
        => (values ?? []).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0)
            .Select(v => v.Length > 300 ? v[..300] : v).Distinct(StringComparer.Ordinal).Take(12).ToList();

    private static string? Truncate(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

/// <summary>Builds and appends the runtime-owned evidence record for a completed tool call.</summary>
public static class ReceiptRecorder
{
    public static bool ShouldRecord(string toolName) => toolName is "bash" or "run_code" or "write" or "edit";

    public static SessionEvent? RecordAfterToolResult(
        Session session,
        SessionEvent callEvent,
        SessionEvent resultEvent,
        string? workspaceRoot)
    {
        SessionPayloads.ToolCall call;
        SessionPayloads.ToolResult result;
        try
        {
            call = SessionEventRead.ToolCallOf(callEvent);
            result = SessionEventRead.ToolResultOf(resultEvent);
        }
        catch
        {
            return null;
        }
        if (!ShouldRecord(call.Name)) return null;

        using var argsDoc = ParseArgs(call.Arguments);
        var args = argsDoc.RootElement;
        var text = result.Message.Content
            .OfType<ToolResultBlock>()
            .SelectMany(b => b.Content.OfType<TextBlock>())
            .Select(b => b.Text)
            .Aggregate("", (a, b) => a + b).Trim();
        var command = call.Name is "bash" or "run_code" ? GetString(args, "command") ?? GetString(args, "code") : null;
        if (call.Name == "run_code") command = "run_code: " + (command ?? "");
        var files = call.Name is "write" or "edit"
            ? new[] { GetString(args, "file_path") ?? GetString(args, "path") ?? "file" }.Where(f => f.Length > 0).ToList()
            : new List<string>();
        var (exitCode, passed) = Outcome(call.Name, result, text);
        var label = call.Name switch
        {
            "write" => "Wrote " + files.FirstOrDefault(),
            "edit" => "Edited " + files.FirstOrDefault(),
            "bash" => GetString(args, "description") ?? Short(command, 120),
            _ => call.Name,
        };
        var kind = ReceiptEvidenceClassifier.KindOf(call.Name, command);
        var summary = call.Name is "write" or "edit"
            ? (passed ? "Workspace file changed" : "File change failed")
            : exitCode is null
                ? (passed ? "Command completed" : "Command failed")
                : $"exit {exitCode} · {(passed ? "passed" : "failed")}";
        var payload = new ReceiptEvidencePayload(
            Id: "ev_" + Ids.New(),
            Kind: kind,
            Title: string.IsNullOrWhiteSpace(label) ? call.Name : label!,
            Command: command,
            ExitCode: exitCode,
            Passed: passed,
            Summary: summary,
            Detail: text.Length > 1600 ? text[..1600] + "\n…" : text,
            SourceSeq: resultEvent.Seq,
            Turn: result.Turn,
            Step: result.Step,
            CapturedAt: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            TreeHash: WorkspaceFingerprint.Compute(workspaceRoot),
            Files: files);
        return session.Append(ReceiptEventTypes.Evidence, payload, new Session.AppendOptions(Ignorable: true));
    }

    private static JsonDocument ParseArgs(string arguments)
    {
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments); }
        catch (JsonException) { return JsonDocument.Parse("{}"); }
    }

    private static string? GetString(JsonElement args, string name)
        => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static (int? ExitCode, bool Passed) Outcome(string tool, SessionPayloads.ToolResult result, string text)
    {
        if (tool == "bash" && result.Meta is { } meta && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("exitCode", out var ec)
            && ec.ValueKind == JsonValueKind.Number && ec.TryGetInt32(out var metaExit))
            return (metaExit, metaExit == 0 && result.Error is null);
        if (tool == "bash")
        {
            var exit = ParseExitCode(text);
            var failedMarker = text.Contains("[timed out]", StringComparison.Ordinal)
                || text.Contains("[aborted]", StringComparison.Ordinal);
            if (exit is not null) return (exit, exit == 0 && !failedMarker);
            if (failedMarker) return (null, false);
            return (0, result.Error is null);
        }
        if (tool == "run_code" && result.Meta is { } codeMeta && codeMeta.ValueKind == JsonValueKind.Object
            && codeMeta.TryGetProperty("exitCode", out var codeExit)
            && codeExit.ValueKind == JsonValueKind.Number && codeExit.TryGetInt32(out var codeInt))
            return (codeInt, codeInt == 0 && result.Error is null);
        return (null, result.Error is null && !result.Message.Content
            .OfType<ToolResultBlock>().Any(b => b.IsError == true));
    }

    public static int? ParseExitCode(string text)
    {
        var marker = text.LastIndexOf("[exit code:", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;
        var start = marker + "[exit code:".Length;
        var end = text.IndexOf(']', start);
        if (end < 0) return null;
        return int.TryParse(text[start..end].Trim(), out var code) ? code : null;
    }

    private static string Short(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var first = text.Split('\n')[0].Trim();
        return first.Length <= max ? first : first[..max] + "…";
    }
}

/// <summary>Folds receipt events into a fresh-evidence view for the UI.</summary>
public static class ReceiptProjector
{
    public static ReceiptView Build(Session session, string? workspaceRoot = null)
    {
        var root = workspaceRoot ?? session.Header.Cwd;
        var treeHash = WorkspaceFingerprint.Compute(root);
        var contract = ReceiptLedger.ResolveContract(session);
        var afterSeq = contract.Seq;
        var evidence = ReceiptLedger.Evidence(session, afterSeq);
        var bySeq = evidence.ToDictionary(x => x.Event.Seq, x => x.Payload);
        var visibleEvidence = evidence.TakeLast(60).Reverse().Select(x => new ReceiptEvidenceView(
            x.Event.Seq, x.Payload.Id, x.Payload.Kind, x.Payload.Title, x.Payload.Command, x.Payload.ExitCode, x.Payload.Passed,
            x.Payload.Summary, x.Payload.Detail, x.Payload.SourceSeq, x.Payload.Turn, x.Payload.Step,
            x.Payload.CapturedAt, x.Payload.TreeHash != treeHash, x.Payload.Files)).ToList();

        var criteria = new List<ReceiptCriterionView>();
        foreach (var criterion in contract.Payload.Criteria)
        {
            var attestEvent = ReceiptLedger.LatestAttestation(session, criterion.Id, afterSeq);
            if (attestEvent is null)
            {
                criteria.Add(new ReceiptCriterionView(criterion.Id, criterion.Text, "unverified", null, null, [], null));
                continue;
            }
            ReceiptAttestationPayload claim;
            try { claim = ReceiptJson.Attestation(attestEvent); }
            catch
            {
                criteria.Add(new ReceiptCriterionView(criterion.Id, criterion.Text, "unverified", null, null, [], "Unreadable receipt claim."));
                continue;
            }
            var invalid = ValidateClaim(claim, bySeq, treeHash);
            var effective = invalid is null ? claim.Status : "unverified";
            criteria.Add(new ReceiptCriterionView(
                criterion.Id, criterion.Text, effective, claim.Status, claim.Note, claim.EvidenceSeqs, invalid));
        }

        string status;
        if (criteria.Count > 0 && criteria.All(c => c.Status == "proven")) status = "proven";
        else if (criteria.Any(c => c.Status == "failed")) status = "failed";
        else if (criteria.Any(c => c.Status == "proven")) status = "partial";
        else status = "unverified";

        var cleanEvent = ReceiptLedger.LatestCleanVerify(session, afterSeq);
        ReceiptCleanVerifyView? clean = null;
        if (cleanEvent is not null)
        {
            try
            {
                var p = ReceiptJson.CleanVerify(cleanEvent);
                clean = new ReceiptCleanVerifyView(p.Id, p.Passed, p.Results, p.StartedAt, p.DurationMs, p.Commit, p.Error, p.TreeHash != treeHash);
            }
            catch { /* corrupt manual-verification record is omitted */ }
        }

        var proven = criteria.Count(c => c.Status == "proven");
        var downgraded = criteria.Count(c => c.ClaimedStatus == "proven" && c.Status != "proven");
        var summary = status switch
        {
            "proven" => $"All {criteria.Count} criteria are backed by fresh evidence for this workspace state.",
            "failed" => $"{criteria.Count(c => c.Status == "failed")} criterion has failed evidence.",
            "partial" => $"{proven} of {criteria.Count} criteria are proven; the rest still need fresh evidence.",
            _ when downgraded > 0 => $"A claim was downgraded to unverified: {downgraded} criterion no longer has fresh, passing evidence for this workspace state.",
            _ => "No criterion has current evidence yet. Run a check and attest it with its evidence sequence.",
        };

        return new ReceiptView(
            session.Id, status, contract.Payload.Source, criteria, contract.Payload.Assumptions,
            contract.Payload.NonGoals, visibleEvidence, clean, treeHash,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), contract.Seq,
            ReceiptContractFactory.LatestUserPrompt(session.Events), summary);
    }

    private static string? ValidateClaim(
        ReceiptAttestationPayload claim,
        IReadOnlyDictionary<int, ReceiptEvidencePayload> evidenceBySeq,
        string treeHash)
    {
        if (claim.TreeHash != treeHash)
            return "The workspace changed after this claim. Re-run the check before relying on it.";
        if (claim.Status == "proven")
        {
            if (claim.EvidenceSeqs.Count == 0) return "No evidence was cited for this claim.";
            foreach (var seq in claim.EvidenceSeqs)
            {
                if (!evidenceBySeq.TryGetValue(seq, out var evidence))
                    return $"Cited evidence event {seq} is not in the current receipt.";
                if (evidence.TreeHash != treeHash)
                    return $"Evidence event {seq} is stale because the workspace changed.";
                if (!evidence.Passed)
                    return $"Evidence event {seq} recorded a failed result ({evidence.Summary}).";
            }
        }
        if (claim.Status == "failed" && claim.EvidenceSeqs.Count > 0)
        {
            if (claim.EvidenceSeqs.Any(seq => !evidenceBySeq.ContainsKey(seq)))
                return "A cited failure event is missing from the current receipt.";
        }
        return null;
    }
}
