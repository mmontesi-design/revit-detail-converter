using System.Diagnostics;
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DetailConverter.Revit.Services;

namespace DetailConverter.Revit.Commands;

/// <summary>Exports the drafting standards of the current model (template) to JSON.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class ExportStandardsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument?.Document;
        if (doc == null) { message = "Open a project first."; return Result.Failed; }

        var standards = RevitStandards.Read(doc);
        Directory.CreateDirectory(AppPaths.ExportFolder);
        var safeTitle = string.Concat(doc.Title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var path = Path.Combine(AppPaths.ExportFolder, $"standards-{safeTitle}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(standards, new JsonSerializerOptions { WriteIndented = true }));

        var td = new TaskDialog("Export Standards")
        {
            MainInstruction = "Standards exported.",
            MainContent =
                $"{standards.LineStyles.Count} line styles, {standards.LinePatterns.Count} line patterns, " +
                $"{standards.FillPatterns.Count} fill patterns, {standards.FilledRegionTypes.Count} filled region types, " +
                $"{standards.TextTypes.Count} text types, {standards.DetailItems.Count} detail item types, " +
                $"{standards.InsulationInstances} insulation elements.\n\n{path}",
        };
        td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the folder");
        if (td.Show() == TaskDialogResult.CommandLink1)
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenSettingsFolderCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        Directory.CreateDirectory(AppPaths.SettingsFolder);
        if (!File.Exists(AppPaths.MappingFile)) new Core.Mapping.MappingProfile().Save(AppPaths.MappingFile);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.SettingsFolder}\"") { UseShellExecute = true });
        return Result.Succeeded;
    }
}
