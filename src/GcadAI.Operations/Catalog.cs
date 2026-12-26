// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System.Collections.Generic;
using Gssoft.Gscad.DatabaseServices;

namespace GcadAI.Operations
{
    internal static class Catalog
    {
        public static Obj Read(Database db, Transaction tr)
        {
            bool truncated = false;
            var dimensions = new List<Obj>();
            List<string> Names(ObjectId tableId)
            {
                var result = new List<string>();
                var table = (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead);
                foreach (ObjectId id in table)
                {
                    if (result.Count >= 2048)
                    {
                        truncated = true;
                        break;
                    }
                    var entry = (SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (entry.IsDependent)
                        continue;
                    if (entry is BlockTableRecord b && (b.IsLayout || b.IsAnonymous || b.IsFromExternalReference || b.IsDynamicBlock || b.IsFromOverlayReference || b.IsUnloaded))
                        continue;
                    if (entry is TextStyleTableRecord style && style.IsShapeFile)
                        continue;
                    if (entry is DimStyleTableRecord dim)
                    {
                        var font = (TextStyleTableRecord)tr.GetObject(dim.Dimtxsty, OpenMode.ForRead);
                        dimensions.Add(new Obj
                        {
                            ["name"] = dim.Name,
                            ["text_style"] = font.Name,
                            ["text_height"] = font.TextSize > 0 ? font.TextSize : dim.Dimtxt,
                            ["scale"] = dim.Dimscale,
                            ["linear_factor"] = dim.Dimlfac,
                            ["current"] = id == db.Dimstyle
                        });
                    }
                    result.Add(entry.Name);
                }
                return result;
            }
            var catalog = new Obj
            {
                ["linetypes"] = Names(db.LinetypeTableId),
                ["text_styles"] = Names(db.TextStyleTableId),
                ["dimension_styles"] = Names(db.DimStyleTableId),
                ["dimension_details"] = dimensions,
                ["static_blocks"] = Names(db.BlockTableId),
                ["truncated"] = truncated
            };
            return catalog;
        }
    }
}
