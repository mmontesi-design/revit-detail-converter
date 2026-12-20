namespace DetailConverter.Revit.Services;

public static class AppPaths
{
    public static string SettingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DetailConverter");

    public static string MappingFile => Path.Combine(SettingsFolder, "mapping.json");

    public static string LastImportFile => Path.Combine(SettingsFolder, "last-import.json");

    public static string ExportFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DetailConverter");

    public static string LogFile => Path.Combine(SettingsFolder, "last-import-log.txt");
}
