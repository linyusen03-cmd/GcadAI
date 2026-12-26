using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;

namespace GcadAI.Input;

internal static class InputEngine
{
    internal static JsonElement Prompt(Document doc, string kind, JsonElement? options, Action check)
    {
        var spec = new InputSpec(kind, options);
        void Guard()
        {
            check();
            if (!doc.Editor.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity))
                throw new InputFault("UNSUPPORTED_UCS", "当前输入仅支持 UCS 与 WCS 重合。");
            if (kind == "angle" && (doc.Database.Angdir || Math.Abs(doc.Database.Angbase) > 1e-12 ||
                (int)doc.Database.Aunits != 0))
                throw new InputFault("UNSUPPORTED_ANGLE_MODE", "角度输入要求十进制度、零基准且逆时针为正。");
        }
        return InputSession.Run(spec, (index, first, guard) => Read(doc, spec, index, first, guard), Guard, TimeProvider.System);
    }

    private static bool Ok(PromptStatus status) => status switch
    {
        PromptStatus.OK => true,
        PromptStatus.None => false,
        PromptStatus.Cancel => throw new InputFault("CANCELLED", "已取消本次输入。"),
        _ => throw new InputFault("INPUT_FAILED", "CAD 输入状态 " + status)
    };

    private static object? Read(Document doc, InputSpec spec, int index, double[]? first, Action guard)
    {
        var editor = doc.Editor;
        string message = spec.Message(index);
        switch (spec.Kind)
        {
            case "point":
            case "two_points":
                var point = new PromptPointOptions(message) { AllowNone = true, AllowArbitraryInput = false };
                if (first != null)
                {
                    point.UseBasePoint = true;
                    point.BasePoint = new Point3d(first[0], first[1], first[2]);
                }
                var picked = editor.GetPoint(point);
                return Ok(picked.Status) ? picked.Value.ToArray() : null;
            case "angle":
                var angle = editor.GetAngle(new PromptAngleOptions(message)
                {
                    AllowNone = true,
                    AllowZero = true,
                    AllowArbitraryInput = false,
                    UseAngleBase = false,
                    UseDefaultValue = false
                });
                return Ok(angle.Status) ? InputSession.Degrees(angle.Value) : null;
            case "distance":
                var distance = editor.GetDistance(new PromptDistanceOptions(message)
                {
                    AllowNone = true,
                    AllowZero = true,
                    AllowNegative = false,
                    Only2d = false,
                    AllowArbitraryInput = false,
                    UseDefaultValue = false
                });
                return Ok(distance.Status) ? distance.Value : null;
            case "integer":
                var integer = editor.GetInteger(new PromptIntegerOptions(message)
                {
                    AllowNone = true,
                    AllowZero = true,
                    AllowNegative = true,
                    AllowArbitraryInput = false,
                    UseDefaultValue = false
                });
                return Ok(integer.Status) ? integer.Value : null;
            case "real":
                var number = editor.GetDouble(new PromptDoubleOptions(message)
                {
                    AllowNone = true,
                    AllowZero = true,
                    AllowNegative = true,
                    AllowArbitraryInput = false,
                    UseDefaultValue = false
                });
                return Ok(number.Status) ? number.Value : null;
            case "string":
                var text = editor.GetString(new PromptStringOptions(message)
                {
                    AllowSpaces = spec.Spaces,
                    UseDefaultValue = false
                });
                return Ok(text.Status) && !string.IsNullOrEmpty(text.StringResult) ? text.StringResult : null;
            case "keyword":
                var keys = new PromptKeywordOptions(message) { AllowNone = true, AllowArbitraryInput = false };
                foreach (var key in spec.Keywords) keys.Keywords.Add(key);
                var selected = editor.GetKeywords(keys);
                return selected.Status == PromptStatus.Keyword || Ok(selected.Status) ? selected.StringResult : null;
            case "entity":
                var entity = editor.GetEntity(new PromptEntityOptions(message)
                {
                    AllowNone = true,
                    AllowObjectOnLockedLayer = true
                });
                guard();
                return Ok(entity.Status) ? Handles(doc, [entity.ObjectId])[0] : null;
            case "selection":
                var selection = editor.GetSelection(new PromptSelectionOptions
                {
                    MessageForAdding = message,
                    AllowDuplicates = false,
                    RejectObjectsFromNonCurrentSpace = true,
                    RejectPaperspaceViewport = true,
                    AllowSubSelections = false
                });
                if (!Ok(selection.Status)) return null;
                using (var set = selection.Value)
                {
                    guard();
                    if (set.Count > spec.Max || set.Count < spec.Min)
                        throw new InputFault("OUT_OF_RANGE", "选择数量超出允许范围。");
                    return Handles(doc, set.GetObjectIds());
                }
            default: throw InputFault.Invalid("未知输入类型。");
        }
    }

    // No transaction is held while the operator is interacting with the native editor.
    private static string[] Handles(Document doc, ObjectId[] ids)
    {
        var db = doc.Database;
        var output = new string[ids.Length];
        using var tx = db.TransactionManager.StartOpenCloseTransaction();
        for (int i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            if (id.IsNull || !id.IsValid || id.IsErased || id.IsEffectivelyErased ||
                tx.GetObject(id, OpenMode.ForRead) is not Entity e || e.OwnerId != db.CurrentSpaceId)
                throw new InputFault("WRONG_SPACE", "选择对象已失效或不属于当前空间。");
            output[i] = e.Handle.Value.ToString("X");
        }
        return output;
    }
}
