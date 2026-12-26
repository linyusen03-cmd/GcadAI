using System.Text.Json;

namespace GcadAI.Input;

internal static class InputSession
{
    internal static double Degrees(double radians) => radians * (180.0 / Math.PI);

    // Returning null means Enter. Cancellation and native errors never select defaults.
    internal static JsonElement Run(InputSpec spec, Func<int, double[]?, Action, object?> read, Action check, TimeProvider clock)
    {
        long started = clock.GetTimestamp();
        void Guard()
        {
            check();
            if (spec.TimeoutMs is int ms && clock.GetElapsedTime(started).TotalMilliseconds >= ms)
                throw new InputFault("TIMEOUT", "输入已超时，本次结果已丢弃。");
        }

        object? value = null;
        bool used = false;
        int count = spec.Kind == "two_points" ? 2 : 1;
        for (int i = 0; i < count; i++)
        {
            Guard();
            object? answer;
            try { answer = read(i, value as double[], Guard); }
            finally { Guard(); }
            used |= answer == null;
            object item = spec.Validate(answer ?? spec.Default(i));
            value = i == 0 ? item : new[] { (double[])value!, (double[])item };
        }
        var output = new Dictionary<string, object>
        {
            ["kind"] = spec.Kind,
            ["value"] = value!,
            ["used_default"] = used
        };
        if (spec.Kind is "point" or "two_points") output["frame"] = "WCS";
        if (spec.Kind is "point" or "two_points" or "distance") output["unit"] = "drawing_units";
        if (spec.Kind == "angle") output["unit"] = "degrees";
        if (spec.Kind == "selection") output["count"] = ((string[])value!).Length;
        var json = JsonSerializer.SerializeToElement(output);
        Guard();
        return json;
    }
}
