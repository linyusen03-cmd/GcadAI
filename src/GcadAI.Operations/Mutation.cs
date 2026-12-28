// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    /// <summary>Validated operations live only for the current request. No Entity is cached in a plan.</summary>
    internal sealed class Mutation
    {
        public string Kind;
        public string BeforeTag;
        public int CellCount;
        public int VertexCount;
        public int AttributeCount;
        public long Handle;
        public string Layer;
        public int? Color;
        public LineWeight? Weight;
        public ObjectId? LineType;
        public double? LineScale;
        public ObjectId? TextStyle;
        public readonly Obj Expected = new Obj();
        public Func<DrawingContext, Entity> Factory;
        public Action<DrawingContext, Entity> Configure;
        public Action<DrawingContext, Entity> AfterAppend;
        public Action<DrawingContext, Entity> ExtraCheck;
        public bool Creating => Factory != null;
        private void ApplyStyle(Entity e)
        {
            if (LineType.HasValue)
                e.LinetypeId = LineType.Value;
            if (LineScale.HasValue)
                e.LinetypeScale = LineScale.Value;
            if (Weight.HasValue)
                e.LineWeight = Weight.Value;
            if (TextStyle.HasValue)
            {
                if (e is DBText single)
                    single.TextStyleId = TextStyle.Value;
                else if (e is MText multi)
                    multi.TextStyleId = TextStyle.Value;
            }
        }
        public void Apply(DrawingContext c)
        {
            Entity e;
            if (Creating)
            {
                e = Factory(c);
                bool registered = false;
                try
                {
                    e.SetDatabaseDefaults(c.Db);
                    e.Linetype = "ByLayer";
                    e.LineWeight = LineWeight.ByLayer;
                    ApplyStyle(e);
                    Configure?.Invoke(c, e);
                    e.LayerId = c.WritableLayer(Layer).ObjectId;
                    e.ColorIndex = Color ?? 256;
                    c.Owner.AppendEntity(e);
                    c.Tx.AddNewlyCreatedDBObject(e, true);
                    registered = true;
                    Handle = e.Handle.Value;
                    AfterAppend?.Invoke(c, e);
                }
                finally { if (!registered) e.Dispose(); }
            }
            else
            {
                var before = c.Find(Handle) ?? throw new Fault("NOT_FOUND", "Target vanished.");
                e = (Entity)c.Tx.GetObject(before.ObjectId, OpenMode.ForWrite);
                if (Layer != null)
                    e.LayerId = c.WritableLayer(Layer).ObjectId;
                if (Color.HasValue)
                    e.ColorIndex = Color.Value;
                ApplyStyle(e);
                Configure?.Invoke(c, e);
                e.RecordGraphicsModified(true);
                // On a freshly reopened DWG, 25.3.1 defers the modification flag
                // until the existing object is closed for write, even after Commit.
                e.DowngradeOpen();
            }
        }
        public void Check(DrawingContext c)
        {
            var e = c.Find(Handle) ?? throw new Fault("VERIFY_FAILED", "Entity not found in the target space.");
            Obj actual = Snapshot.EntityData(c, e, Expected.Has("format_digest"));
            string field = Verification.Difference(Expected, actual, 1e-7);
            if (field != null)
            {
                var detail = new Obj { ["handle"] = Handle.ToString("X"), ["field"] = field };
                if (!Angles.IsAngle(field) && Expected.Has(field) && !(Expected[field] is System.Collections.IEnumerable) && !(actual.Get(field) is System.Collections.IEnumerable))
                {
                    detail["expected"] = Expected[field];
                    detail["actual"] = actual.Get(field);
                }
                throw new Fault("VERIFY_FAILED", "Readback differs at " + field + ".", detail);
            }
            ExtraCheck?.Invoke(c, e);
        }
    }

    internal static partial class Writer
    {
        private const double MinLength = 1e-8;
        private static readonly string[] Common = { "layer", "color_index", "linetype", "linetype_scale", "lineweight" };
        private static double Size(Obj p, string name, double? fallback = null) => p.Num(name, fallback, MinLength, 1e10);
        private static double Angle(Obj p, string name, double fallback = 0) => p.Num(name, fallback, 0, Math.PI * 2 - 1e-12);
        private static Point3d Pt(Obj p, string key) => Point(p.Get(key), key);
        private static void RequireDistinct(Point3d a, Point3d b, string what)
        {
            if (a.DistanceTo(b) < MinLength)
                throw Fault.Invalid(what + " must be distinct.");
        }
        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static string SafeText(object value, string field, int max, bool empty = false)
        {
            string text = Obj.StringValue(value, field, max, empty);
            if (text.Any(char.IsControl) || text.Contains("%<") || text.Contains(">%"))
                throw Fault.Invalid(field + " contains a control character or CAD field expression.");
            return text;
        }
        private static string Kind(string type)
        {
            switch (type.ToUpperInvariant())
            {
                case "LINE":
                    return "Line";
                case "CIRCLE":
                    return "Circle";
#if GCADAI_CONTROLLED
                case "ELLIPSE":
                    return "Ellipse";
                case "SOLID":
                    return "Solid";
#endif
                case "ARC":
                    return "Arc";
                case "POINT":
                case "DBPOINT":
                    return "Point";
                case "POLYLINE":
                case "LWPOLYLINE":
                    return "Polyline";
                case "TEXT":
                case "DBTEXT":
                    return "Text";
                case "MTEXT":
                    return "MText";
                case "BLOCKREFERENCE":
                case "INSERT":
                    return "BlockReference";
                case "TABLE":
                    return "Table";
                case "HATCH":
                    return "Hatch";
                case "ALIGNEDDIMENSION":
                    return "AlignedDimension";
                case "RADIALDIMENSION":
                    return "RadialDimension";
                case "DIAMETRICDIMENSION":
                    return "DiametricDimension";
                case "POINT3ANGULARDIMENSION":
                    return "Point3AngularDimension";
                case "LINEANGULARDIMENSION2":
                    return "LineAngularDimension2";
                case "ORDINATEDIMENSION":
                    return "OrdinateDimension";
                case "ARCDIMENSION":
                    return "ArcDimension";
                case "LEADER":
                    return "Leader";
                case "MLEADER":
                    return "MLeader";
                case "ROTATEDDIMENSION":
                    return "RotatedDimension";
                default:
                    throw new Fault("UNSUPPORTED_ENTITY", "Unsupported writable type: " + type);
            }
        }
        private static string[] Allowed(string kind, bool create)
        {
            string fields;
            switch (kind)
            {
                case "Line":
                    fields = "start end";
                    break;
                case "Circle":
                    fields = "center radius";
                    break;
#if GCADAI_CONTROLLED
                case "Ellipse" when create:
                    fields = "center major_axis ratio";
                    break;
                case "Solid" when create:
                    fields = "vertices";
                    break;
#endif
                case "Point":
                    fields = "position";
                    break;
                case "Arc":
                    fields = "center radius start_angle end_angle";
                    break;
                case "Polyline":
                    fields = create ? "vertices closed elevation bulges widths constant_width" : "vertices closed bulges widths constant_width";
                    break;
                case "Text":
                    fields = "position text height rotation width_factor text_style alignment";
                    break;
                case "MText":
                    fields = "position contents height width rotation text_style alignment";
                    break;
                case "BlockReference":
                    fields = create ? "position name rotation scale attributes" : "attributes";
                    break;
                case "Table":
                    fields = create ? "position cells row_height column_width" : "cells";
                    break;
                case "Hatch":
                    fields = create ? "boundary_handle boundary_etag holes pattern pattern_scale pattern_angle" : "pattern pattern_scale pattern_angle";
                    break;
                case "AlignedDimension":
                    fields = "start end dim_line_point text dim_style dim_scale text_position";
                    break;
                case "RotatedDimension":
                    fields = "start end dim_line_point text rotation dim_style dim_scale text_position";
                    break;
                case "RadialDimension":
                    fields = create ? "center chord leader_length text dim_style" : "text dim_style";
                    break;
                case "DiametricDimension":
                    fields = create ? "chord far_chord leader_length text dim_style" : "text dim_style";
                    break;
                case "Point3AngularDimension":
                    fields = create ? "center start end arc_point text dim_style" : "text dim_style";
                    break;
                case "LineAngularDimension2":
                    fields = create ? "start end second_start second_end arc_point text dim_style" : "text dim_style";
                    break;
                case "OrdinateDimension":
                    fields = create ? "position leader_end axis origin text dim_style" : "text dim_style";
                    break;
                case "ArcDimension":
                    fields = create ? "center start end arc_point text dim_style" : "text dim_style";
                    break;
                case "Leader":
                    fields = create ? "vertices arrow dim_style dim_scale" : "arrow dim_style dim_scale";
                    break;
                case "MLeader":
#if GCADAI_CONTROLLED
                    fields = create ? "vertices branches height text leader_style" : "branch";
#else
                    fields = create ? "vertices height text leader_style" : "text height";
#endif
                    break;
                default:
                    throw new Fault("UNSUPPORTED_ENTITY", "Only explicitly supported entities can be written.");
            }
            return fields.Split(' ').Concat(Common).Concat(new[] { create ? "type" : "delta" }).ToArray();
        }
        public static Mutation Prepare(DrawingContext c, Obj item, bool create, Dictionary<string, int> newLayers)
        {
            Entity old = null;
            Obj s = item;
            string kind;
            var op = new Mutation();
            if (create)
            {
                kind = Kind(s.Str("type"));
                if (s.Has("style_from")) MatchStyle(c, s, kind);
            }
            else
            {
                item.Only("handle", "etag", "set");
                op.Handle = HandleValue(item.Str("handle"));
                old = c.Find(op.Handle) ?? throw new Fault("NOT_FOUND", "Entity missing or in another space.");
                kind = Snapshot.Kind(old);
                if (old is Table oldTable)
                {
                    long count = (long)oldTable.Rows.Count * oldTable.Columns.Count;
                    if (count <= 0 || count > 10000)
                        throw new Fault("PROTECTED_OBJECT", "Only tables of 1..10000 cells can be edited.");
                    op.CellCount = (int)count;
                }
                else if (old is BlockReference oldBlock)
                    op.AttributeCount = oldBlock.AttributeCollection.Count;
                else if (old is Polyline oldPolyline)
                    op.VertexCount = oldPolyline.NumberOfVertices;
                if (old.IsAProxy || !old.Visible || old.HasFields)
                    throw new Fault("PROTECTED_OBJECT", "Proxy, invisible or field-backed object.");
                c.WritableLayer(old.Layer);
                GuardAssociations(old);
                var snapshot = Snapshot.EntityData(c, old);
                string original = (string)snapshot["etag"];
                op.BeforeTag = original;
                if (!string.Equals(original, item.Str("etag", null, 64), StringComparison.Ordinal))
                    throw new Fault("STALE_ENTITY", "Entity changed since it was read.", new Obj { ["handle"] = Hex(old.Handle) });
                s = item.Map("set");
                if (s.Has("style_from")) MatchStyle(c, s, kind);
                if (s.Count == 0)
                    throw Fault.Invalid("set must contain changes.");
                foreach (var key in new[] { "visible", "linetype", "linetype_scale", "lineweight", "color_index" })
                    if (!s.Has(key))
                        op.Expected[key] = snapshot[key];
                if (!s.Has("color_index") && snapshot.Has("rgb"))
                    op.Expected["rgb"] = snapshot["rgb"];
                if (old is BlockReference && !(old is Table))
                {
                    foreach (var key in new[] { "name", "rotation", "scale", "normal", "definition" })
                        op.Expected[key] = snapshot[key];
                    if (!s.Has("delta"))
                    {
                        op.Expected["position"] = snapshot["position"];
                        if (!s.Has("attributes")) op.Expected["attributes"] = snapshot["attributes"];
                    }
                }
                if (old is Table)
                {
                    foreach (var key in new[] { "format_digest", "rotation", "table_style", "rows", "columns" })
                        op.Expected[key] = snapshot[key];
                    if (!s.Has("cells"))
                        op.Expected["table_digest"] = snapshot["table_digest"];
                    if (!s.Has("delta"))
                        op.Expected["position"] = snapshot["position"];
                }
            }
#if GCADAI_CONTROLLED
            if (kind is not ("Line" or "Circle" or "Arc" or "Polyline" or "Text" or "MText" or
                "AlignedDimension" or "RotatedDimension" or "Leader" or "BlockReference")
                && !(create && kind is "RadialDimension" or "DiametricDimension" or "Point3AngularDimension"
                    or "MLeader" or "Ellipse" or "Solid" or "Hatch")
                && !(kind == "MLeader" && !create && s.Count == 1 && s.Has("branch"))
                && !(kind == "Table" && !create && s.Count == 1 && s.Has("cells")))
                throw new Fault("UNSUPPORTED_ENTITY", "此图元类型未在受控读写版开放。");
#endif
            op.Kind = kind;
            s.Only(Allowed(kind, create));
            op.Expected["type"] = kind;
            if (create || s.Has("layer"))
            {
                string layer = s.Str("layer");
                op.Layer = newLayers.ContainsKey(layer) ? newLayers.Keys.First(n => Same(n, layer)) : c.WritableLayer(layer).Name;
                op.Expected["layer"] = op.Layer;
            }
            else
                op.Expected["layer"] = old.Layer;
            if (create || s.Has("color_index"))
            {
                op.Color = s.Int("color_index", 0, 256, 256);
                op.Expected["color_index"] = op.Color.Value;
            }
            PrepareStyle(c, op, s);
            if (!create && (old is BlockReference b) && !(old is Table))
                GuardBlock(c, b);
            if (!create && s.Has("delta"))
            {
                s.Only(Common.Concat(new[] { "delta" }).ToArray());
                if (old is BlockReference insert && !(old is Table))
                {
                    var delta = Pt(s, "delta") - Point3d.Origin;
                    var targets = new List<Obj>();
                    foreach (ObjectId id in insert.AttributeCollection)
                    {
                        var att = c.Read<AttributeReference>(id);
                        c.WritableLayer(att.Layer);
                        GuardAssociations(att);
                        if (att.HasFields || att.IsMTextAttribute || att.IsAProxy)
                            throw new Fault("PROTECTED_ATTRIBUTE", "Cannot move block references containing complex attributes.");
                        targets.Add(new Obj { ["handle"] = Hex(att.Handle), ["tag"] = att.Tag, ["text"] = att.TextString, ["position"] = XYZ(att.Position + delta) });
                    }
                    op.Expected["attributes"] = targets;
                }
                SetMove(op, old, Pt(s, "delta") - Point3d.Origin);
                return op;
            }
            if (!create && s.Keys.All(k => Common.Contains(k)))
                return op;

            switch (kind)
            {
                case "Ellipse" when create:
                case "Solid" when create:
                    CreatePlanarShape(op, s);
                    break;
                case "Circle":
                    {
                        var circle = old as Circle;
                        var center = s.Has("center") || create ? Pt(s, "center") : circle.Center;
                        double radius = Size(s, "radius", circle?.Radius);
                        if (create)
                            op.Factory = _ => new Circle(center, Vector3d.ZAxis, radius);
                        else
                            op.Configure = (_, e) => { var v = (Circle)e; if (s.Has("center")) v.Center = center; if (s.Has("radius")) v.Radius = radius; };
                        op.Expected["center"] = XYZ(center);
                        op.Expected["radius"] = radius;
                        break;
                    }
                case "Line":
                    {
                        var line = old as Line;
                        var a = s.Has("start") || create ? Pt(s, "start") : line.StartPoint;
                        var b2 = s.Has("end") || create ? Pt(s, "end") : line.EndPoint;
                        RequireDistinct(a, b2, "Line endpoints");
                        if (create)
                            op.Factory = _ => new Line(a, b2);
                        else
                            op.Configure = (_, e) => { var v = (Line)e; if (s.Has("start")) v.StartPoint = a; if (s.Has("end")) v.EndPoint = b2; };
                        op.Expected["start"] = XYZ(a);
                        op.Expected["end"] = XYZ(b2);
                        break;
                    }
                case "Point":
                    {
                        var pos = Pt(s, "position");
                        if (create)
                            op.Factory = _ => new DBPoint(pos);
                        else
                            op.Configure = (_, e) => ((DBPoint)e).Position = pos;
                        op.Expected["position"] = XYZ(pos);
                        break;
                    }
                case "Arc":
                    {
                        var arc = old as Arc;
                        var center = s.Has("center") || create ? Pt(s, "center") : arc.Center;
                        double radius = Size(s, "radius", arc?.Radius);
                        if (create && (!s.Has("start_angle") || !s.Has("end_angle")))
                            throw Fault.Invalid("Arc angles are required in degrees.");
                        double a = Angle(s, "start_angle", arc?.StartAngle ?? 0), z = Angle(s, "end_angle", arc?.EndAngle ?? 0);
                        if (Math.Abs(a - z) < 1e-9 || Math.Abs(a - z) > Math.PI * 2 - 1e-9)
                            throw Fault.Invalid("Use different start_angle and end_angle values.");
                        if (create)
                            op.Factory = _ => new Arc(center, Vector3d.ZAxis, radius, a, z);
                        else
                            op.Configure = (_, e) =>
                            {
                                var v = (Arc)e;
                                if (s.Has("center"))
                                    v.Center = center;
                                if (s.Has("radius"))
                                    v.Radius = radius;
                                if (s.Has("start_angle"))
                                    v.StartAngle = a;
                                if (s.Has("end_angle"))
                                    v.EndAngle = z;
                            };
                        op.Expected["center"] = XYZ(center);
                        op.Expected["radius"] = radius;
                        op.Expected["start_angle"] = a;
                        op.Expected["end_angle"] = z;
                        break;
                    }
                case "Polyline":
                    SetPolyline(op, s, old as Polyline);
                    break;
                case "Text":
                case "MText":
                    SetText(op, s, old);
                    break;
                case "BlockReference":
                    SetBlock(c, op, s, old as BlockReference);
                    break;
                case "Table":
                    SetTable(c, op, s, old as Table);
                    break;
                case "Hatch":
                    SetHatch(c, op, s, old as Hatch);
                    break;
                case "AlignedDimension":
                case "RotatedDimension":
                    SetDimension(op, s, old as Dimension);
                    ApplyDimensionStyle(c, op, s);
                    if (s.Has("dim_scale"))
                    {
                        double scale = s.Num("dim_scale", null, 1e-6, 10000);
                        op.Configure += (_, e) => ((Dimension)e).Dimscale = scale;
                        op.Expected["dim_scale"] = scale;
                    }
                    if (s.Has("text_position"))
                    {
                        Point3d label = Pt(s, "text_position");
                        op.Configure += (_, e) => ((Dimension)e).TextPosition = label;
                        op.Expected["text_position"] = XYZ(label);
                    }
                    if (create)
                        op.AfterAppend += (_, e) => ((Dimension)e).RecomputeDimensionBlock(true);
                    else if (s.Has("start") || s.Has("text_position") || s.Has("dim_scale"))
                        op.Configure += (_, e) => ((Dimension)e).RecomputeDimensionBlock(true);
                    break;
                case "RadialDimension":
                case "DiametricDimension":
                case "Point3AngularDimension":
                case "LineAngularDimension2":
                case "OrdinateDimension":
                case "ArcDimension":
                case "Leader":
                case "MLeader":
                    Annotate(c, op, s, old);
                    if (create && kind is "RadialDimension" or "DiametricDimension" or "Point3AngularDimension")
                        op.AfterAppend += (_, e) => ((Dimension)e).RecomputeDimensionBlock(true);
                    break;
            }
            return op;
        }
        private static void SetMove(Mutation op, Entity old, Vector3d delta)
        {
            if (delta.Length < MinLength)
                throw Fault.Invalid("delta must be nonzero.");
            if (old is Dimension dim)
                op.Expected["text_position"] = XYZ(dim.TextPosition + delta);
            else if (old is Line line)
            {
                op.Expected["start"] = XYZ(line.StartPoint + delta);
                op.Expected["end"] = XYZ(line.EndPoint + delta);
            }
            else if (old is Circle circle)
                op.Expected["center"] = XYZ(circle.Center + delta);
            else if (old is Arc arc)
                op.Expected["center"] = XYZ(arc.Center + delta);
            else if (old is Polyline pl)
                op.Expected["vertices"] = Enumerable.Range(0, pl.NumberOfVertices).Select(i => XYZ(pl.GetPoint3dAt(i) + delta)).ToArray();
            else if (old is DBText t)
                op.Expected["position"] = XYZ(t.Position + delta);
            else if (old is MText m)
                op.Expected["position"] = XYZ(m.Location + delta);
            else if (old is DBPoint p)
                op.Expected["position"] = XYZ(p.Position + delta);
            else if (old is BlockReference b)
                op.Expected["position"] = XYZ(b.Position + delta);
            else
                throw Fault.Invalid("Cannot move this type.");
            op.Configure = (_, e) => e.TransformBy(Matrix3d.Displacement(delta));
        }
    }
}
