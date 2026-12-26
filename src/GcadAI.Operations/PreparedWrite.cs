using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;

namespace GcadAI.Operations;

// The prepared writer is transaction-local. Only the detached evidence survives a command.
internal interface IPreparedWrite
{
    int AffectedCount { get; }
    JsonElement Preview();
    void Apply();
    void Check(Document doc, Transaction tx);
    bool Restored(Document doc, Transaction tx);
    JsonElement Receipt(string planId);
    IChangeProof DetachProof();
}

internal interface IChangeProof
{
    bool Unchanged(Document doc, Transaction tx);
    bool Restored(Document doc, Transaction tx);
}
