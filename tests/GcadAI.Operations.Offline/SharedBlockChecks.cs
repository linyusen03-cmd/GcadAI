using System.Text.Json;
using System.Text.Json.Nodes;

namespace GcadAI.Operations.Offline;

// Compile-only assertion helper. The existing offline entry point does not execute it.
// Accept actual Inspect JSON from three independent reads, never a simulated host.
internal static class SharedBlockChecks
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static void M24(JsonElement before, JsonElement preview, JsonElement after, JsonElement restored)
    {
        static bool Equal(JsonElement a, JsonElement b) =>
            JsonNode.DeepEquals(JsonNode.Parse(a.GetRawText()), JsonNode.Parse(b.GetRawText()));
        Require(Equal(before, preview.GetProperty("scope")), "Scope differs from approved read.");
        Require(Equal(before.GetProperty("graph"), after.GetProperty("graph")), "Reference graph changed.");
        Require(Equal(before, restored), "Original scope not restored by U.");
        Require(preview.GetProperty("affected_count").GetInt32() == 2, "Wrong top-level impact.");
        Require(!Equal(before.GetProperty("members"), after.GetProperty("members")), "No native change.");
        var initial = before.GetProperty("members");
        var final = after.GetProperty("members");
        var edited = preview.GetProperty("changed_members").EnumerateArray().Select(x => x.GetString()).ToHashSet();
        Require(edited.Count is 1 or 2 && edited.All(k => k != null && initial.TryGetProperty(k, out _)), "Unknown targets.");
        foreach (var member in initial.EnumerateObject())
        {
            var current = final.GetProperty(member.Name);
            if (!edited.Contains(member.Name)) Require(Equal(member.Value, current), "Unselected member changed.");
            else
            {
                var expected = preview.GetProperty("expected_members").GetProperty(member.Name);
                foreach (var field in expected.EnumerateObject())
                {
                    if (field.Name == "length")
                        Require(Math.Abs(current.GetProperty(field.Name).GetDouble() - field.Value.GetDouble()) < 1e-7, "Length.");
                    else Require(Equal(field.Value, current.GetProperty(field.Name)), "Unexpected field: " + field.Name);
                }
            }
        }
        ValidatePlacements(before);
        ValidatePlacements(after);
    }

    private static void ValidatePlacements(JsonElement scope)
    {
        var graph = scope.GetProperty("graph");
        Require(graph.GetProperty("name").GetString() == "M24_INNER" &&
            graph.GetProperty("direct_count").GetInt32() == 1 &&
            graph.GetProperty("indirect_count").GetInt32() == 2 &&
            graph.GetProperty("instance_count").GetInt32() == 2, "Unexpected M24 reference counts.");
        var members = scope.GetProperty("members").EnumerateObject().ToArray();
        Require(members.Length == 2 && members.Select(m => m.Value.GetProperty("type").GetString()).ToHashSet()
            .SetEquals(["Line", "Text"]), "Expected one line and one text object.");
        string child = graph.GetProperty("direct").EnumerateObject().Single().Name;
        var roots = graph.GetProperty("indirect").EnumerateObject().ToArray();
        Require(roots.Length == 2 && scope.GetProperty("wcs").EnumerateObject().Count() == 2, "Missing instance.");
        var checkedRoots = new HashSet<double>();
        foreach (var root in roots)
        {
            double origin = root.Value.GetProperty("position")[0].GetDouble();
            Require(checkedRoots.Add(origin) && (origin == 500 || origin == 1000), "Unknown root.");
            var world = scope.GetProperty("wcs").GetProperty(root.Name + "/" + child);
            foreach (var m in members)
            {
                var placed = world.GetProperty(m.Name);
                bool line = m.Value.GetProperty("type").GetString() == "Line";
                if (!line) Require(m.Value.GetProperty("text").GetString() == placed.GetProperty("text").GetString(), "Label.");
                foreach (string field in line ? new[] { "start", "end" } : new[] { "position" })
                {
                    var p = m.Value.GetProperty(field);
                    double x = p[0].GetDouble(), y = p[1].GetDouble(), z = p[2].GetDouble();
                    // Independently derived from the two fixture rotations and scales.
                    double[] expected = origin == 500 ? [485 - 3*x, 1030 - 3*y, 3*z] : [990 + y, 995 - x, z];
                    for (int i = 0; i < 3; i++)
                        Require(Math.Abs(placed.GetProperty(field)[i].GetDouble() - expected[i]) <= 1e-7, "WCS mismatch.");
                }
            }
        }
    }
}
