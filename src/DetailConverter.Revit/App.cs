using System.Reflection;
using Autodesk.Revit.UI;

namespace DetailConverter.Revit;

/// <summary>Creates the "Detail Converter" ribbon tab.</summary>
public sealed class App : IExternalApplication
{
    public const string TabName = "Detail Converter";

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            application.CreateRibbonTab(TabName);
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException)
        {
            // Tab already exists.
        }

        var panel = application.CreateRibbonPanel(TabName, "Detail Converter");
        var assemblyPath = Assembly.GetExecutingAssembly().Location;

        var import = new PushButtonData("DC_ImportPdf", "Import\nDetail", assemblyPath, typeof(Commands.ImportPdfCommand).FullName)
        {
            ToolTip = "Convert a PDF or an image (JPG/PNG, scans) of a detail into native detail lines, insulation, filled regions and text notes.",
        };
        var export = new PushButtonData("DC_ExportStandards", "Export\nStandards", assemblyPath, typeof(Commands.ExportStandardsCommand).FullName)
        {
            ToolTip = "Write the line styles, filled region types, text types and detail items of this model to a JSON file.",
        };
        var settings = new PushButtonData("DC_OpenSettings", "Mapping\nFolder", assemblyPath, typeof(Commands.OpenSettingsFolderCommand).FullName)
        {
            ToolTip = "Open the folder with mapping.json, where PDF line widths, fills and text sizes are mapped to office styles.",
        };

        panel.AddItem(import);
        panel.AddItem(export);
        panel.AddItem(settings);
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}
