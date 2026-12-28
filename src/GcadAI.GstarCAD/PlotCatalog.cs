using System.Text.Json;
using GcadAI.Operations;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

internal static class PlotCatalog
{
    internal const string PdfDevice = "DWG To PDF.pc3";

    internal static string Device(PlotSettingsValidator validator, string requested)
    {
        var devices = validator.GetPlotDeviceList().Cast<string>();
        string? name = devices.FirstOrDefault(v => string.Equals(v, requested, StringComparison.OrdinalIgnoreCase));
        if (name == null || !name.Equals(PdfDevice, StringComparison.OrdinalIgnoreCase))
            throw new Rejection("NO_DEVICE", "仅支持本机已安装的 DWG To PDF.pc3 文件设备。");
        return name;
    }

    internal static JsonElement Read(Document doc, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "device");
        var v = PlotSettingsValidator.Current;
        var list = v.GetPlotDeviceList().Cast<string>().Where(n => n.EndsWith(".pc3", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var styles = v.GetPlotStyleSheetList().Cast<string>().Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string device = Device(v, p.Str("device", PdfDevice));
        using var options = new PlotSettings(doc.Database.TileMode);
        v.SetPlotConfigurationName(options, device, null);
        v.RefreshLists(options);
        var media = v.GetCanonicalMediaNameList(options).Cast<string>().ToArray();
        return JsonSerializer.SerializeToElement(new
        {
            document_id = p.Str("document_id"), space = p.Str("space"), device, devices = list,
            media, styles, background = App.GetSystemVariable("BACKGROUNDPLOT"),
            color_dependent = doc.Database.PlotStyleMode, layout = App.GetSystemVariable("CTAB")
        }, Wire.Json);
    }
}
