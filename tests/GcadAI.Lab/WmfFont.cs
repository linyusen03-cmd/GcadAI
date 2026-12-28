using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.GraphicsInterface;
using Document = Gssoft.Gscad.ApplicationServices.Document;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private object WmfFont(Document doc)
    {
        const string style = "M3_WMF_CN";
        const string fontFile = "simhei.ttf";
        const int gb2312 = 134;
        var db = doc.Database;
        RequireA(doc, db);
        RequireBlankSource(doc);
        Check(!doc.IsReadOnly && !wmfInside && pendingWmf == null && wmfWindowRequest == null &&
            wmfStage == 0 && wmfWindowStage == 0 && !wmfWindowFailed && wmfOwner == null &&
            Gssoft.Gscad.ApplicationServices.Core.Application.DocumentManager.Count == 1 &&
            File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), fontFile)),
            "WMF_FONT_SCOPE");
        string marker = Path.Combine(folder, "wmf.local");
        Plain(marker);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string expected = FormattableString.Invariant($"{process.Id}:{process.StartTime.ToUniversalTime().Ticks}:WMF");
        Check(new FileInfo(marker).Length == expected.Length &&
            File.ReadAllText(marker, System.Text.Encoding.ASCII) == expected, "WMF_GRANT");
        var initial = db.Textstyle;
        using (doc.LockDocument())
        {
            RequireA(doc, db);
            RequireBlankSource(doc);
            using var tx = db.TransactionManager.StartTransaction();
            var styles = (TextStyleTable)tx.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
            Check(!styles.Has(style), "WMF_STYLE_EXISTS");
            using var created = new TextStyleTableRecord { Name = style };
            created.FileName = fontFile;
            created.Font = new FontDescriptor("SimHei", false, false, gb2312, 0);
            styles.Add(created);
            tx.AddNewlyCreatedDBObject(created, true);
            Check(created.Font.CharacterSet == gb2312 && db.Textstyle == initial, "WMF_CHARSET");
            tx.Commit();
        }
        RequireA(doc, db);
        using var read = db.TransactionManager.StartTransaction();
        var table = (TextStyleTable)read.GetObject(db.TextStyleTableId, OpenMode.ForRead);
        var actual = (TextStyleTableRecord)read.GetObject(table[style], OpenMode.ForRead);
        var font = actual.Font;
        Check(db.Textstyle == initial && font.CharacterSet == gb2312 && actual.Name == style &&
            !actual.IsShapeFile && !actual.IsDependent, "WMF_STYLE_VERIFY");
        var evidence = new { style, font.TypeFace, font.CharacterSet, actual.FileName, handle = actual.Handle.ToString() };
        read.Abort();
        return evidence;
    }
}
