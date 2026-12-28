using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace GcadAI.Tests;

/// <summary>Reads PE and CLR metadata without loading any plugin or CAD assembly.</summary>
internal static class PluginMetadata
{
    public static void Inspect()
    {
        var binary = Path.GetFullPath("src/GcadAI.Plugin/bin/Release/net8.0-windows/GcadAI.Plugin.dll");
        using var stream = File.OpenRead(binary);
        using var pe = new PEReader(stream);
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || !pe.HasMetadata)
            throw new InvalidDataException("Expected a managed AMD64 assembly");
        var reader = pe.GetMetadataReader();
#if GCADAI_CONTROLLED
        if (reader.TypeDefinitions.Select(h => reader.GetString(reader.GetTypeDefinition(h).Name))
                .Any(type => type is "EraseBatch" or "FrameExport"))
            throw new InvalidDataException("Lab-only file or fault-injection handler present in controlled DLL.");
        var resources = reader.ManifestResources.Select(h => reader.GetManifestResource(h)).ToArray();
        var names = resources.Select(r => reader.GetString(r.Name)).ToHashSet(StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal)
        {
            "Portable/gcadai.exe", "Portable/scripts/gcad.py", "Portable/scripts/probe.py",
            "Portable/adapters/gcadai-mcp/server.py", "Portable/adapters/gcadai-mcp/tools_v2.py",
            "Portable/schemas/request-v2.schema.json", "Portable/schemas/response-v2.schema.json"
        };
        foreach (string module in new[] { "gcadai", "gcad_engineering" })
            foreach (string f in Directory.EnumerateFiles("src/gcadai-python/" + module, "*.py"))
                required.Add($"Portable/src/gcadai-python/{module}/{Path.GetFileName(f)}");
        if (resources.Length != required.Count || !names.SetEquals(required) || resources.Any(r => !r.Implementation.IsNil))
            throw new InvalidDataException("Invalid embedded client resources.");
        Console.WriteLine($"Portable runtime: {resources.Length} embedded files, no external resources");
#endif
        var references = reader.AssemblyReferences
            .Select(h => reader.GetString(reader.GetAssemblyReference(h).Name)).ToHashSet();
#if GCADAI_CONTROLLED
        // GlyphTypeface reads the installed font's cmap before a WMF export.
        // Only accept the framework assembly already supplied by Windows Desktop 8.
        var presentation = reader.AssemblyReferences.Select(reader.GetAssemblyReference)
            .Single(r => reader.GetString(r.Name) == "PresentationCore");
        if (presentation.Version != new Version(8, 0, 0, 0)
            || Convert.ToHexString(reader.GetBlobBytes(presentation.PublicKeyOrToken)) != "31BF3856AD364E35")
            throw new InvalidDataException("Unexpected font provider");
        references.Remove("PresentationCore");
#endif
        if (!references.Contains("GcCoreMgd") || !references.Contains("GcDbMgd")
            || references.Any(n => !n.StartsWith("System.", StringComparison.Ordinal)
                && n is not ("GcCoreMgd" or "GcDbMgd" or "GcMgd" or "WindowsBase"))) // PointToScreen returns System.Windows.Point
            throw new InvalidDataException("Unexpected DLL dependency");
        var labMembers = new List<string>();
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            var name = reader.GetString(member.Name);
            if (name == "Save" && member.Parent.Kind == HandleKind.TypeReference)
            {
                var owner = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                if (reader.GetString(owner.Namespace) == "System.Drawing" && reader.GetString(owner.Name) == "Image")
                    continue; // native off-screen image encoded to PNG, not Database.Save()
            }
            if (name is "SaveAs" or "Erase") labMembers.Add(name);
            if (name is "GetTypeFromProgID" or "GetActiveObject" or "get_AcadApplication" or "GetLispSymbol"
                or "SetLispSymbol" or "Save" or "SetSystemVariable"
                or "get_ValidatedSettings" or "get_ValidatedConfig")
                throw new InvalidDataException($"Disallowed CAD member {name}");
        }
#if GCADAI_LAB_IO || GCADAI_CONTROLLED
        if (labMembers.Count != 2 || !labMembers.Contains("SaveAs") || !labMembers.Contains("Erase"))
            throw new InvalidDataException("Unexpected gated save or erase references");
#else
        if (labMembers.Count != 0) throw new InvalidDataException("No SaveAs/Erase in an ordinary package");
#endif

        string AttributeName(CustomAttribute attr)
        {
            if (attr.Constructor.Kind != HandleKind.MemberReference) return "";
            var parent = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor).Parent;
            if (parent.Kind != HandleKind.TypeReference) return "";
            var reference = reader.GetTypeReference((TypeReferenceHandle)parent);
            return reader.GetString(reference.Name);
        }

        var attributes = reader.GetAssemblyDefinition().GetCustomAttributes()
            .Select(h => AttributeName(reader.GetCustomAttribute(h))).ToList();
        if (!attributes.Contains("ExtensionApplicationAttribute") || !attributes.Contains("CommandClassAttribute"))
            throw new InvalidDataException("Missing assembly registration");
        var commands = new HashSet<string>();
        foreach (var h in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(h);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0
                && reader.GetString(method.GetImport().Name) is not ("GetNamedPipeClientSessionId" or "PostMessageW"))
                throw new InvalidDataException("Unreviewed native call");
            foreach (var item in method.GetCustomAttributes())
            {
                var attr = reader.GetCustomAttribute(item);
                if (AttributeName(attr) != "CommandMethodAttribute") continue;
                var blob = reader.GetBlobReader(attr.Value);
                if (blob.ReadUInt16() != 1) throw new InvalidDataException("Bad command metadata");
                string command = blob.ReadSerializedString() ?? "";
                var flags = blob.ReadInt32();
                // GstarCAD CommandFlags: NoUndoMarker = 1 << 24, NoInternalLock = 1 << 17.
                if (((flags & (1 << 24)) == 0) != (command == "GCADAIM2APPLY")
                    || (flags & ((1 << 17) | 1)) != 0 || !commands.Add(command))
                    throw new InvalidDataException($"Unsafe command flags or duplicate {command}");
            }
        }
        if (!commands.SetEquals(["GCADAIM2APPLY", "GCADAIM2INPUT", "GCADAIM2PREVIEW", "GCADAIM2UNDO", "GCADAISTOP"]))
            throw new InvalidDataException("Unexpected command set");
    }
}
