using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Document = Gssoft.Gscad.ApplicationServices.Document;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private readonly HashSet<string> specialized = new();

    private static void RequireBlankSource(Document source)
    {
        var db = source.Database;
        Check(Sys("DBMOD") == 0 && db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db)
              && db.TransactionManager.NumberOfActiveTransactions == 0, "NEED_BLANK_MODEL_A");
        using var read = db.TransactionManager.StartTransaction();
        var owner = (BlockTableRecord)read.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        Check(!owner.Cast<ObjectId>().Any(id => !id.IsErased), "NEED_BLANK_MODEL_A");
        read.Abort();
    }

    private static void AddStandards(Database db, Transaction tx, BlockTableRecord model)
    {
        var layers = (LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForWrite);
        var fonts = (TextStyleTable)tx.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
        var styles = (DimStyleTable)tx.GetObject(db.DimStyleTableId, OpenMode.ForWrite);
        var originalText = (TextStyleTableRecord)tx.GetObject(db.Textstyle, OpenMode.ForRead);
        var originalDim = (DimStyleTableRecord)tx.GetObject(db.Dimstyle, OpenMode.ForRead);
        Check(!originalText.IsDependent && !originalText.IsShapeFile && !originalDim.IsDependent &&
              originalDim.Name == "ISO-25" && db.Clayer == layers["0"], "TEMPLATE_STYLE");

        void Add(Entity e)
        {
            model.AppendEntity(e);
            tx.AddNewlyCreatedDBObject(e, true);
        }

        string[] names = ["M2_LOCKED", "M2_FROZEN", "M2_OFF"];
        for (int i = 0; i < names.Length; i++)
        {
            using var layer = new LayerTableRecord { Name = names[i] };
            var layerId = layers.Add(layer);
            tx.AddNewlyCreatedDBObject(layer, true);
            int y = (i + 1) * 1000;
            using var line = new Line(new Point3d(0, y, 0), new Point3d(1000, y, 0));
            line.SetDatabaseDefaults(db);
            line.LayerId = layerId;
            Add(line);
            if (i == 0) layer.IsLocked = true;
            if (i == 1) layer.IsFrozen = true;
            if (i == 2) layer.IsOff = true;
        }

        var textIds = new ObjectId[2];
        var dimensionIds = new ObjectId[2];
        for (int i = 0; i < 2; i++)
        {
            using var font = (TextStyleTableRecord)originalText.Clone();
            Check(font.ObjectId.IsNull, "TEXT_CLONE");
            font.Name = "M2_TX_0" + (i + 1);
            font.TextSize = 0;
            textIds[i] = fonts.Add(font);
            tx.AddNewlyCreatedDBObject(font, true);

            using var style = (DimStyleTableRecord)originalDim.Clone();
            Check(style.ObjectId.IsNull, "DIM_CLONE");
            style.Name = "M2_DIM_0" + (i + 1);
            dimensionIds[i] = styles.Add(style);
            tx.AddNewlyCreatedDBObject(style, true);
            style.Dimtxsty = textIds[i];
            style.Dimtxt = i == 0 ? 2.5 : 3.5;
            style.Dimscale = i == 0 ? 50 : 25;
            style.Dimlfac = 1;
        }

        using var dim = new AlignedDimension();
        dim.SetDatabaseDefaults(db);
        dim.DimensionStyle = dimensionIds[0];
        dim.Dimscale = 50;
        dim.XLine1Point = Point3d.Origin;
        dim.XLine2Point = new Point3d(5000, 0, 0);
        dim.DimLinePoint = new Point3d(2500, -500, 0);
        dim.DimensionText = "复核 <> mm";
        Add(dim);
        using var links = dim.GetPersistentReactorIds();
        Check(!dim.HasFields && (links == null || links.Count == 0), "ASSOCIATED_DIM");

        using var text = new DBText();
        text.SetDatabaseDefaults(db);
        text.TextStyleId = textIds[0];
        text.Position = new Point3d(2400, 1800, 0);
        text.Height = 125;
        text.TextString = "%%c20 %%p2";
        Add(text);
        using var multi = new MText();
        multi.SetDatabaseDefaults(db);
        multi.TextStyleId = textIds[1];
        multi.Location = new Point3d(2400, 1400, 0);
        multi.TextHeight = 125;
        multi.Width = 1800;
        multi.Contents = @"第一行\P第二行";
        Add(multi);
    }

    // Only inspect the template's existing paper space. Never invoke LayoutManager,
    // switch WorkingDatabase or create a layout/viewport in the active document.
    private static (string? Name, int Count, bool Clean) Paper(Database db, Transaction tx)
    {
        var id = SymbolUtilityServices.GetBlockPaperSpaceId(db);
        if (id.IsNull || !id.IsValid || id.IsErased) return (null, 0, false);
        var owner = (BlockTableRecord)tx.GetObject(id, OpenMode.ForRead);
        if (!owner.IsLayout || owner.LayoutId.IsNull) return (null, 0, false);
        var layout = (Layout)tx.GetObject(owner.LayoutId, OpenMode.ForRead);
        int count = 0;
        bool clean = !layout.ModelType;
        foreach (ObjectId item in owner)
        {
            if (item.IsErased) continue;
            Check(++count <= 128, "PAPER_LIMIT");
            if (tx.GetObject(item, OpenMode.ForRead) is not Viewport) clean = false;
        }
        return (layout.LayoutName, count, clean);
    }

    private static string SelectExistingPaper(Database db)
    {
        Check(db.Insunits == UnitsValue.Undefined, "UNIT_NOT_UNDEFINED");
        using (var tx = db.TransactionManager.StartTransaction())
        {
            var paper = Paper(db, tx);
            tx.Abort();
            if (!paper.Clean) return "NO_CLEAN_PAPER";
        }
        try { db.TileMode = false; }
        catch (NotImplementedException) { return "TILEMODE_UNSUPPORTED"; }
        catch (NotSupportedException) { return "TILEMODE_UNSUPPORTED"; }
        catch (Gssoft.Gscad.Runtime.Exception e) when (e.ErrorStatus.ToString() is "NotImplementedYet" or "NotApplicable")
        {
            return "TILEMODE_UNSUPPORTED";
        }
        return !db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockPaperSpaceId(db)
            ? "PAPER_REQUESTED" : "PAPER_UNCONFIRMED";
    }

    private static object AuditStandards(Document doc)
    {
        int dbmod = Sys("DBMOD");
        var db = doc.Database;
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "TRANSACTION");
        var layers = new List<object>();
        var textStyles = new List<object>();
        var dimStyles = new List<object>();
        var entities = new List<object>();
        var layout = (string)App.GetSystemVariable("CTAB");
        var currentLayer = (string)App.GetSystemVariable("CLAYER");
        int cvport = Sys("CVPORT");
        using var tr = db.TransactionManager.StartTransaction();
        var paper = Paper(db, tr);
        foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
        {
            if (id.IsErased) continue;
            Check(layers.Count < 128, "LAYER_LIMIT");
            var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
            layers.Add(new
            {
                handle = id.Handle.ToString(),
                name = layer.Name,
                locked = layer.IsLocked,
                frozen = layer.IsFrozen,
                off = layer.IsOff,
                current = id == db.Clayer,
                hidden = layer.IsHidden,
                dependent = layer.IsDependent,
                plottable = layer.IsPlottable,
                colorIndex = layer.Color.ColorIndex
            });
        }
        foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead))
        {
            if (id.IsErased) continue;
            Check(textStyles.Count < 128, "STYLE_LIMIT");
            var style = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
            textStyles.Add(new
            {
                handle = id.Handle.ToString(),
                name = style.Name,
                file = style.FileName,
                height = style.TextSize,
                current = id == db.Textstyle,
                shape = style.IsShapeFile,
                dependent = style.IsDependent
            });
        }
        foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead))
        {
            if (id.IsErased) continue;
            Check(dimStyles.Count < 128, "STYLE_LIMIT");
            var dim = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
            var font = (TextStyleTableRecord)tr.GetObject(dim.Dimtxsty, OpenMode.ForRead);
            dimStyles.Add(new
            {
                handle = id.Handle.ToString(),
                name = dim.Name,
                textStyle = font.Name,
                textHeight = dim.Dimtxt,
                scale = dim.Dimscale,
                factor = dim.Dimlfac,
                current = id == db.Dimstyle,
                dependent = dim.IsDependent
            });
        }
        var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        foreach (ObjectId id in model)
        {
            if (id.IsErased) continue;
            Check(entities.Count < 128, "MODEL_LIMIT");
            var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
            object feature = entity switch
            {
                Line line => new { start = line.StartPoint.ToArray(), end = line.EndPoint.ToArray() },
                DBText text => new
                {
                    text = text.TextString,
                    position = text.Position.ToArray(),
                    style = text.TextStyleName,
                    height = text.Height
                },
                MText multi => new
                {
                    text = multi.Text,
                    contents = multi.Contents,
                    position = multi.Location.ToArray(),
                    style = ((TextStyleTableRecord)tr.GetObject(multi.TextStyleId, OpenMode.ForRead)).Name,
                    height = multi.TextHeight,
                    width = multi.Width
                },
                AlignedDimension d => new
                {
                    start = d.XLine1Point.ToArray(),
                    end = d.XLine2Point.ToArray(),
                    dimLinePoint = d.DimLinePoint.ToArray(),
                    text = d.DimensionText,
                    measurement = d.Measurement,
                    style = d.DimensionStyleName,
                    scale = d.Dimscale,
                    factor = d.Dimlfac,
                    textHeight = d.Dimtxt
                },
                _ => throw new InvalidDataException("UNEXPECTED_ENTITY")
            };
            entities.Add(new { handle = id.Handle.ToString(), type = entity.GetType().Name, layer = entity.Layer, feature });
        }
        tr.Abort();
        Check(dbmod == Sys("DBMOD") && ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) &&
              Paths.Equals(doc.Name, db.Filename) && layout == (string)App.GetSystemVariable("CTAB"), "CHANGED");
        return new
        {
            path = db.Filename,
            dbmod,
            readOnly = doc.IsReadOnly,
            insunits = (int)db.Insunits,
            unit = db.Insunits.ToString(),
            tileMode = db.TileMode,
            layout,
            cvport,
            currentLayer,
            count = entities.Count,
            entities,
            layers,
            textStyles,
            dimStyles,
            paperLayout = paper.Name,
            paperCount = paper.Count,
            paperClean = paper.Clean
        };
    }
}
