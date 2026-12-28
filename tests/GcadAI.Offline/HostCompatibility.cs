using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace GcadAI.Tests;

// A public member in a managed SDK can still be a NotImplementedException stub.
// Check direct references without executing either the plugin or vendor assemblies.
internal static class HostCompatibility
{
    public static void Inspect()
    {
        var binary = Path.GetFullPath("src/GcadAI.Plugin/bin/Release/net8.0-windows/GcadAI.Plugin.dll");
        using var stream = File.OpenRead(binary);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var used = new HashSet<string>();
        foreach (var h in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(h);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            var ns = metadata.GetString(type.Namespace);
            if (ns.StartsWith("Gssoft.Gscad.", StringComparison.Ordinal))
                used.Add($"{ns}.{metadata.GetString(type.Name)}.{metadata.GetString(member.Name)}");
        }
        var matched = new HashSet<string>();
        var stubs = new SortedSet<string>();
        var lineOverrides = new HashSet<string>();
        string home = Environment.GetEnvironmentVariable("GCADHOME") ?? @"C:\浩辰CAD\浩辰CAD 2026";
        foreach (var file in new[] { "GcDbMgd.dll", "GcCoreMgd.dll", "GcMgd.dll" })
        {
            using var host = File.OpenRead(Path.Combine(home, file));
            using var sdk = new PEReader(host);
            var reader = sdk.GetMetadataReader();
            foreach (var h in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(h);
                string name = reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
                if (!name.StartsWith("Gssoft.Gscad.", StringComparison.Ordinal)) continue;
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    string key = $"{name}.{reader.GetString(method.Name)}";
                    // C# emits callvirt to Curve. The only edited type is Line, which overrides both setters.
                    bool lineOverride = name == "Gssoft.Gscad.DatabaseServices.Line"
                        && reader.GetString(method.Name) is "set_StartPoint" or "set_EndPoint"
                        && method.Attributes.HasFlag(MethodAttributes.Virtual)
                        && !method.Attributes.HasFlag(MethodAttributes.NewSlot);
                    if (!used.Contains(key) && !lineOverride) continue;
                    if (used.Contains(key)) matched.Add(key);
                    if (method.RelativeVirtualAddress == 0 ||
                        (method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
                        continue;
                    var il = sdk.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
                    if (il is not [0x73, _, _, _, 0x0a, 0x7a, ..])
                    {
                        if (lineOverride && il is { Length: > 8 }) lineOverrides.Add(reader.GetString(method.Name));
                        continue;
                    }
                    var constructor = reader.GetMemberReference(
                        MetadataTokens.MemberReferenceHandle(BitConverter.ToInt32(il, 1) & 0xffffff));
                    if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
                    var exception = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
                    var exceptionName = reader.GetString(exception.Name);
                    if (name == "Gssoft.Gscad.DatabaseServices.Curve"
                        && reader.GetString(method.Name) is "set_StartPoint" or "set_EndPoint") continue;
                    if (exceptionName is "NotImplementedException" or "NotSupportedException")
                        stubs.Add($"{key} ({exceptionName})");
                }
            }
        }
        Console.WriteLine($"Host metadata: {matched.Count}/{used.Count} referenced type/member names matched");
        if (lineOverrides.Count != 2) throw new InvalidDataException("Missing Line endpoint overrides");
        if (matched.Count == 0 || matched.Count != used.Count || stubs.Count != 0)
            throw new InvalidDataException("Host API stubs: " + string.Join(", ", stubs));
    }
}
