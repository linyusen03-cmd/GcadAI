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
        foreach (string key in new[] { "WMFBKGND", "WMFFOREGND" })
        {
            try
            {
                object value = Gssoft.Gscad.ApplicationServices.Core.Application.GetSystemVariable(key);
                evidence[key] = new { type = value?.GetType().Name, value = value?.ToString() };
            }
            catch (Exception ex) { evidence[key] = new { unavailable = DimFailure(ex) }; }
        }
        RequireA(doc, doc.Database);
        Check(dbmod == Sys("DBMOD"), "VECTOR_AUDIT_CHANGED");
        return evidence;
    }
}
