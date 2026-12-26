namespace GcadAI.Protocol;

// Validated per-transaction ceiling on GstarCAD 26.2.0.1226. Count actual
// attribute references, including default values supplied by the drawing.
internal static class BlockLimits
{
    public const int References = 1000;
    public const int Attributes = 2000;
}
