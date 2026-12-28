using Document = Gssoft.Gscad.ApplicationServices.Document;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private object VectorAudit(Document doc)
    {
        RequireA(doc, doc.Database);
        int dbmod = Sys("DBMOD");
        var evidence = new Dictionary<string, object>
        {
            ["filedia"] = Sys("FILEDIA"),
            ["cmdactive"] = Sys("CMDACTIVE"),
            ["dbmod"] = dbmod
        };
        try { evidence["cli"] = doc.Editor.UseCommandLineInterface; }
        catch (Gssoft.Gscad.Runtime.Exception ex) { evidence["cliError"] = ex.ErrorStatus.ToString(); }
        catch (NotImplementedException) { evidence["cliError"] = "NotImplementedException"; }
        RequireA(doc, doc.Database);
        Check(dbmod == Sys("DBMOD"), "VECTOR_AUDIT_CHANGED");
        return evidence;
    }
}
