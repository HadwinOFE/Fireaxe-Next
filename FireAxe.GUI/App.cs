namespace FireAxe;

public static class App
{
    public const string LegacyDocumentDirectoryName = "FireAxe";
    public const string DocumentDirectoryName = "FireAxe Next";
    public static DocumentDirectoryMigrationResult? InitialMigrationResult { get; internal set; }

    public static string GetLegacyDocumentDirectoryPath()
        => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), LegacyDocumentDirectoryName);

    public static string GetDocumentDirectoryPath()
        => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), DocumentDirectoryName);

    public static string GetLogDirectoryPath() => Path.Join(GetDocumentDirectoryPath(), "Logs");
}
