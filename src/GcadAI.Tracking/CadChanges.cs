using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Tracking;

// One instance per subscribed document, retained across deactivations.
internal sealed class CadChanges : IDisposable
{
    private readonly Document _doc;
    private readonly Database _db;
    private readonly ChangeJournal _journal;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private bool _disposed;
    private int _missed;

    public CadChanges(Document doc, string documentId)
    {
        _doc = doc;
        _db = doc.Database;
        _journal = new(documentId);
        try
        {
            doc.CommandWillStart += Starting;
            doc.CommandEnded += Ended;
            doc.CommandFailed += Interrupted;
            doc.CommandCancelled += Interrupted;
            _db.ObjectOpenedForModify += Opening;
            _db.ObjectAppended += Added;
            _db.ObjectReappended += Added;
            _db.ObjectUnappended += Removed;
            _db.ObjectModified += Modified;
            _db.ObjectErased += Erased;
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _doc.CommandWillStart -= Starting;
        _doc.CommandEnded -= Ended;
        _doc.CommandFailed -= Interrupted;
        _doc.CommandCancelled -= Interrupted;
        _db.ObjectOpenedForModify -= Opening;
        _db.ObjectAppended -= Added;
        _db.ObjectReappended -= Added;
        _db.ObjectUnappended -= Removed;
        _db.ObjectModified -= Modified;
        _db.ObjectErased -= Erased;
    }

    public long Sequence => _journal.Sequence;
    public void Gap(string reason) => _journal.Gap(reason);
    public void BeforeJob(string requestId, bool undo) => _journal.BeforeJob(requestId, undo);
    public void AfterJob(bool? committed, bool verified) => _journal.AfterJob(committed, verified);

    public ChangePage Changes(string documentId, long since)
    {
        if (_disposed) return new(documentId, Sequence, true, "closed", []);
        CheckContinuity();
        return _journal.Changes(documentId, since);
    }

    private void CheckContinuity()
    {
        if (Interlocked.Exchange(ref _missed, 0) != 0) Gap("thread_changed");
    }

    private void Notify(Action action)
    {
        if (_disposed) return;
        if (Environment.CurrentManagedThreadId != _thread)
        {
            Interlocked.Exchange(ref _missed, 1);
            return;
        }
        try { action(); }
        catch (Exception) { Gap("event_failed"); }
    }

    private void Starting(object sender, CommandEventArgs e) => Notify(() => _journal.Start(e.GlobalCommandName));
    private void Ended(object sender, CommandEventArgs e) => Notify(() => _journal.End(e.GlobalCommandName, true));
    private void Interrupted(object sender, CommandEventArgs e) => Notify(() => _journal.End(e.GlobalCommandName, false));
    private void Opening(object sender, ObjectEventArgs e) => Notify(() => Observe(e.DBObject, Signal.Before));
    private void Added(object sender, ObjectEventArgs e) => Notify(() => Observe(e.DBObject, Signal.Add));
    private void Removed(object sender, ObjectEventArgs e) => Notify(() => Observe(e.DBObject, Signal.Delete));
    private void Modified(object sender, ObjectEventArgs e) => Notify(() => Observe(e.DBObject, Signal.Modify));
    private void Erased(object sender, ObjectErasedEventArgs e) =>
        Notify(() => Observe(e.DBObject, e.Erased ? Signal.Delete : Signal.Add));

    private void Observe(DBObject obj, Signal signal)
    {
        if (obj is not Entity entity) return;
        if (signal == Signal.Before && (entity.IsErased || entity.IsNewObject)) return;
        if (signal == Signal.Modify && entity.IsErased) signal = Signal.Delete;
        _journal.Observe(entity.Handle.ToString(), signal, signal == Signal.Before ? Fingerprint(entity) : null);
    }

    // Compare selected fields only. Equality is not evidence that every property is unchanged.
    private static string Fingerprint(Entity entity)
    {
        object? data = entity switch
        {
            Line line => new { a = line.StartPoint.ToArray(), b = line.EndPoint.ToArray() },
            Circle circle => new { center = circle.Center.ToArray(), circle.Radius },
            Arc arc => new { center = arc.Center.ToArray(), arc.Radius, arc.StartAngle, arc.EndAngle },
            Polyline pl when pl.NumberOfVertices <= 4096 => new
            {
                pl.Closed,
                pl.Elevation,
                vertices = Enumerable.Range(0, pl.NumberOfVertices).Select(i => new
                {
                    point = pl.GetPoint2dAt(i).ToArray(),
                    bulge = pl.GetBulgeAt(i),
                    startWidth = pl.GetStartWidthAt(i),
                    endWidth = pl.GetEndWidthAt(i)
                }).ToArray()
            },
            DBText text => new { text.TextString, point = text.Position.ToArray(), text.Rotation, text.Height },
            MText text => new { text.Contents, point = text.Location.ToArray(), text.Rotation, text.TextHeight },
            BlockReference block => new { definition = block.BlockTableRecord.Handle.ToString(), transform = block.BlockTransform.ToArray() },
            RotatedDimension d => new
            {
                a = d.XLine1Point.ToArray(),
                b = d.XLine2Point.ToArray(),
                point = d.DimLinePoint.ToArray(),
                d.DimensionText,
                d.Rotation
            },
            AlignedDimension dim => new
            {
                a = dim.XLine1Point.ToArray(),
                b = dim.XLine2Point.ToArray(),
                point = dim.DimLinePoint.ToArray(),
                dim.DimensionText
            },
            _ => null
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = entity.GetType().Name,
            layer = entity.LayerId.Handle.ToString(),
            entity.ColorIndex,
            data
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public void Flush()
    {
        if (_disposed || Environment.CurrentManagedThreadId != _thread) return;
        CheckContinuity();
        if (!_journal.AwaitingRead && !_journal.MissingEnd) return;
        try
        {
            if (!ReferenceEquals(App.DocumentManager.MdiActiveDocument, _doc) || !_doc.IsActive ||
                !App.IsQuiescent || !_doc.Editor.IsQuiescent || !string.IsNullOrEmpty(_doc.CommandInProgress) ||
                _db.TransactionManager.NumberOfActiveTransactions != 0) return;
            if (_journal.MissingEnd)
            {
                Gap("missing_command_end");
                return;
            }
            using var tr = _db.TransactionManager.StartTransaction();
            _journal.Flush(handle =>
            {
                var key = new Handle(long.Parse(handle, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                if (!_db.TryGetObjectId(key, out var id)) return null;
                if (!id.IsValid || id.IsNull || !id.Handle.Equals(key)) throw new InvalidDataException();
                if (id.IsErased) return null;
                return Fingerprint((Entity)tr.GetObject(id, OpenMode.ForRead));
            });
            tr.Commit();
            if (!ReferenceEquals(App.DocumentManager.MdiActiveDocument, _doc)) Gap("activation_during_read");
        }
        catch (Exception) { Gap("read_failed"); }
    }
}
