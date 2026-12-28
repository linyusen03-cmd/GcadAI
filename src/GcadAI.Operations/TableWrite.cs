using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.TableWorkflow;

namespace GcadAI.Operations;

internal sealed class TableWrite : IPreparedWrite
{
    private readonly DrawingContext original;
    private readonly TablePlan plan;
    private readonly int count;
    private long target;
    private bool started, applied, verified;
    private Evidence? proof;
    public int AffectedCount => 1;

    internal TableWrite(DrawingContext c, string method, Obj p)
    {
        original = c;
        plan = new TablePlan(c, method, p);
        count = OwnerCount(c);
        if (!plan.AddsTable) target = plan.Source;
    }

    private static int OwnerCount(DrawingContext c)
    {
        int total = 0;
        foreach (ObjectId id in c.Owner)
            if (!id.IsNull && !id.IsErased && ++total > 250000)
                throw new Fault("SCAN_LIMIT", "Table verification exceeds 250000 resident objects.");
        return total;
    }

    private Obj Summary()
    {
        var result = original.Envelope();
        result["method"] = plan.Method;
        result["count"] = AffectedCount;
        result["affected_count"] = AffectedCount;
        foreach (string field in new[] { "rows", "columns", "layer", "position", "table_style", "row_heights", "column_widths" })
            result[field] = plan.Expected[field];
        if (plan.Source != 0)
        {
            result["source_handle"] = plan.Source.ToString("X");
            result["before_etag"] = plan.BeforeTag!;
        }
        return result;
    }

    public JsonElement Preview()
    {
        if (started) throw Fault.Invalid("Table plan already started.");
        var result = Summary();
        result["dry_run"] = true;
        result["committed"] = false;
        result["changes"] = plan.Changes;
        result["insunits"] = (int)original.Db.Insunits;
        if (plan.Method == "trim_table")
        {
            result["removed_columns"] = plan.Changes["columns"];
            result["empty_cells_checked"] = (int)plan.Expected["rows"] * plan.Changes.List("columns").Count;
        }
        return Json.Export(result);
    }

    public void Apply()
    {
        var c = original;
        if (started || c.Tx.IsDisposed || !c.Matches(c.Doc) || c.Doc.IsReadOnly || c.Db.CurrentSpaceId != c.Owner.ObjectId)
            throw Fault.Invalid("Invalid table transaction or document.");
        started = true;
        var source = plan.Source == 0 ? null : FindTable(c, plan.Source);
        if (source != null && Capture(c, source).Str("etag") != plan.BeforeTag)
            throw new Fault("STALE_ENTITY", "Source table changed after preparation.");
        c.WritableLayer(plan.Expected.Str("layer"));
        try
        {
            if (plan.AddsTable)
            {
                var owner = (BlockTableRecord)c.Tx.GetObject(c.Owner.ObjectId, OpenMode.ForWrite);
                var table = source == null ? new Table() : (Table)source.Clone();
                bool registered = false;
                try
                {
                    if (source == null)
                    {
                        plan.Configure(table);
                        table.GenerateLayout();
                    }
                    owner.AppendEntity(table);
                    target = table.Handle.Value;
                    c.Tx.AddNewlyCreatedDBObject(table, true);
                    registered = true;
                    if (source != null) plan.Configure(table);
                    table.RecomputeTableBlock(true);
                    table.RecordGraphicsModified(true);
                }
                finally { if (!registered) table.Dispose(); }
            }
            else
            {
                var table = (Table)c.Tx.GetObject(source!.ObjectId, OpenMode.ForWrite);
                plan.Configure(table);
                table.RecomputeTableBlock(true);
                table.RecordGraphicsModified(true);
                table.DowngradeOpen();
            }
            applied = true;
        }
        catch (Gssoft.Gscad.Runtime.Exception e) { throw new Fault("CAD_WRITE_ERROR", e.Message); }
    }

    public void Check(Document doc, Transaction tx)
    {
        verified = false;
        if (!applied || !original.Matches(doc)) throw Fault.Invalid("Invalid table verification.");
        var c = new DrawingContext(doc, tx, original.Envelope());
        var table = FindTable(c, target);
        var actual = Capture(c, table);
        string? diff = Verification.Difference(plan.Expected, actual, 1e-7);
        if (diff != null) throw new Fault("VERIFY_FAILED", $"Table {target:X} differs at {diff}.");
        for (int r = 0; r < table.Rows.Count; r++)
            if (table.Rows[r].Height + 1e-7 < table.Rows[r].MinimumHeight)
                throw new Fault("VERIFY_FAILED", $"Row {r} is below its native minimum height.");
        for (int k = 0; k < table.Columns.Count; k++)
            if (table.Columns[k].Width + 1e-7 < table.Columns[k].MinimumWidth)
                throw new Fault("VERIFY_FAILED", $"Column {k} is below its native minimum width.");
        if (OwnerCount(c) != count + (plan.AddsTable ? 1 : 0) ||
            plan.Method == "copy_table" && Tag(c, plan.Source) != plan.BeforeTag)
            throw new Fault("VERIFY_FAILED", "Table count or source template changed unexpectedly.");
        if (ReferenceEquals(tx, original.Tx))
        {
            proof = new Evidence(c.Envelope(), plan.Source, target, count, plan.BeforeTag, actual.Str("etag"));
            return;
        }
        if (proof == null || proof.After != actual.Str("etag"))
            throw new Fault("VERIFY_FAILED", "Independent table readback does not match precommit data.");
        verified = true;
    }

    public JsonElement Receipt(string planId)
    {
        if (!verified || proof == null) throw Fault.Invalid("Independent table readback required.");
        var result = Summary();
        result["dry_run"] = false;
        result["committed"] = true;
        result["plan_id"] = planId;
        result["handles"] = new[] { target.ToString("X") };
        result["handle"] = target.ToString("X");
        result["etag"] = proof.After;
        if (plan.Method == "trim_table") result["removed_columns"] = plan.Changes["columns"];
        return Json.Export(result);
    }

    public IChangeProof DetachProof() => proof ?? throw Fault.Invalid("Missing precommit table proof.");

    public bool Restored(Document doc, Transaction tx) => original.Matches(doc) &&
        RestoredState(new DrawingContext(doc, tx, original.Envelope()), plan.Source, target, count, plan.BeforeTag);

    private static string? Tag(DrawingContext c, long h) =>
        c.Find(h) is Table t ? Capture(c, t).Str("etag") : null;

    private static bool RestoredState(DrawingContext c, long source, long target, int count, string? before)
    {
        if (OwnerCount(c) != count || source != 0 && Tag(c, source) != before) return false;
        return target == 0 || target == source || !c.Db.TryGetObjectId(new Handle(target), out var id)
            || id.IsNull || !id.IsValid || id.IsErased || id.IsEffectivelyErased;
    }

    // Only value evidence survives the command. A copy must remain independent
    // and its source must be unchanged both before and after native U.
    private sealed record Evidence(Obj Binding, long Source, long Target, int Count, string? Before, string After) : IChangeProof
    {
        public bool Unchanged(Document doc, Transaction tx)
        {
            var c = new DrawingContext(doc, tx, Binding);
            return OwnerCount(c) == Count + (Target == Source ? 0 : 1) && Tag(c, Target) == After
                && (Source == 0 || Target == Source || Tag(c, Source) == Before);
        }

        public bool Restored(Document doc, Transaction tx) =>
            RestoredState(new DrawingContext(doc, tx, Binding), Source, Target, Count, Before);
    }
}
