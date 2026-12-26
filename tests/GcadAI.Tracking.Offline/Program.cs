using GcadAI.Tracking;

int checks = 0;
void Expect(bool valid, string name)
{
    if (!valid) throw new Exception(name);
    checks++;
}

var a = new ChangeJournal("A", capacity: 2);
var b = new ChangeJournal("B");
ChangePage Since(long since) => a.Changes("A", since);

a.Start("GCADAIM2APPLY");
a.BeforeJob("one", false);
a.Observe("AA", Signal.Add);
a.Observe("AA", Signal.Modify);
a.AfterJob(true, true);
a.Flush(_ => throw new Exception("premature read"));
Expect(Since(0).RequiresReread && a.Sequence == 0, "host command must finish");
a.End("GCADAIM2APPLY", true);
int reads = 0;
a.Flush(h => { reads++; return h == "AA" ? "v1" : null; });
Expect(reads == 1 && Since(0).Changes is [{ RequestId: "one", Source: "plugin", Sequence: 1,
    Objects: [{ Handle: "AA", Kind: "added" }] }], "commit once, duplicate signals coalesce");
Expect(b.Sequence == 0 && !b.Changes("B", 0).RequiresReread && Since(1).Changes.Length == 0,
    "document and activation independence");
Expect(b.Changes("A", 0).Reason == "document_changed" && Since(2).Reason == "invalid_cursor", "stale cursor");

a.Start("GCADAIM2APPLY");
a.BeforeJob("aborted", false);
a.Observe("AA", Signal.Delete);
a.Observe("AB", Signal.Add);
a.AfterJob(false, false);
a.End("GCADAIM2APPLY", true);
a.Flush(_ => throw new Exception("aborted job cannot read"));
Expect(a.Sequence == 1 && !Since(1).RequiresReread, "confirmed rollback has no changes");

a.Start("GCADAIM2UNDO");
a.BeforeJob("u1", true);
a.Start("_U");
a.Observe("AA", Signal.Delete);
a.End("_U", true);
a.AfterJob(true, true);
a.End("GCADAIM2UNDO", true);
a.Flush(_ => null);
Expect(Since(1).Changes is [{ Source: "undo", RequestId: "u1",
    Objects: [{ Handle: "AA", Kind: "deleted" }] }], "nested U keeps original handle");
a.Start("_.REDO");
a.Observe("AA", Signal.Add);
a.End("_.REDO", true);
a.Flush(_ => "v1");
Expect(Since(2).Changes is [{ Source: "redo", Objects: [{ Kind: "added" }] }], "manual redo");
Expect(Since(0) is { Reason: "expired", Changes: [] } && Since(1).Changes.Length == 2,
    "expired batch cannot masquerade as no changes");

a.Start("MOVE");
a.Observe("AA", Signal.Before, "v1");
a.Observe("AA", Signal.Modify);
a.Observe("AA", Signal.Before, "v2");
a.Observe("AB", Signal.Add);
a.Observe("AB", Signal.Delete);
a.End("MOVE", true);
a.Flush(h => h == "AA" ? "v2" : null);
Expect(Since(3).Changes is [{ Source: "manual", Objects: [{ Handle: "AA", Kind: "modified" }] }],
    "earliest before value, transient creation suppressed");
a.Start("MOVE");
a.Observe("AA", Signal.Before, "v2");
a.Observe("AA", Signal.Modify);
a.End("MOVE", true);
a.Flush(_ => "v2");
Expect(Since(4) is { RequiresReread: true, Changes: [], Reason: "unproved_modification" },
    "manual rollback cannot become a committed modification");

void ExpectGap(Action<ChangeJournal> scenario, string reason)
{
    var journal = new ChangeJournal("test", objectLimit: 2);
    scenario(journal);
    var page = journal.Changes("test", 0);
    Expect(page.RequiresReread && page.Changes.Length == 0 && page.Reason == reason, reason);
}
ExpectGap(j => { j.BeforeJob("lost", false); j.Observe("1", Signal.Add); j.AfterJob(null, false); }, "outcome_unknown");
ExpectGap(j => { j.BeforeJob("lost", false); j.AfterJob(true, false); }, "outcome_unknown");
ExpectGap(j => { j.BeforeJob("noevents", false); j.AfterJob(true, true); j.Flush(_ => null); }, "missing_events");
ExpectGap(j => { j.Start("ERASE"); j.Observe("1", Signal.Delete); j.End("ERASE", true); j.Flush(_ => "live"); },
    "event_read_mismatch");
ExpectGap(j => { j.Start("LINE"); j.Observe("1", Signal.Add); j.End("LINE", true); j.Flush(_ => throw new IOException()); },
    "read_failed");
ExpectGap(j => { j.Start("LINE"); j.Observe("1", Signal.Add); j.End("LINE", true); j.Start("MOVE"); }, "missed_boundary");
ExpectGap(j => { j.Start("LINE"); j.Observe("1", Signal.Add); j.End("LINE", false); }, "command_incomplete");
ExpectGap(j => { j.Start("COPY"); foreach (string h in new[] { "1", "2", "3" }) j.Observe(h, Signal.Add); },
    "untrackable_event");
ExpectGap(j => j.Observe("1", Signal.Add), "unscoped_event");
ExpectGap(j => j.Gap("detached"), "detached");
ExpectGap(j => { j.Start("MOVE"); j.Observe("1", Signal.Before, "A"); j.End("MOVE", true);
    j.Flush(_ => "B"); }, "missing_events");
ExpectGap(j => j.Start("MOVE"), "pending");
foreach (var (command, source) in new[] { ("_.U", "undo"), ("REDO", "redo") })
{
    var nested = new ChangeJournal("N");
    nested.Start("EXTERNAL");
    nested.Start(command);
    nested.Observe("AA", Signal.Before, "before");
    nested.Observe("AA", Signal.Modify);
    nested.End(command, true);
    nested.End("EXTERNAL", true);
    nested.Flush(_ => "after");
    Expect(nested.Changes("N", 0).Changes.Single().Source == source, "nested " + command);
}
var mixed = new ChangeJournal("M");
mixed.Start("EXTERNAL");
mixed.Start("UNDO");
mixed.Observe("AA", Signal.Delete);
mixed.End("UNDO", true);
mixed.Observe("BB", Signal.Add);
mixed.End("EXTERNAL", true);
mixed.Flush(h => h == "AA" ? null : "new");
Expect(mixed.Changes("M", 0).Changes.Single().Source == "manual", "mixed external command");
Console.WriteLine($"Tracking offline: {checks} checks passed.");
