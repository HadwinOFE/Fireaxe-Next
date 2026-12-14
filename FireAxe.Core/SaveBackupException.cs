namespace FireAxe;

public sealed class SaveBackupException(string directory)
    : IOException($"Could not back up the original save to \"{directory}\".")
{
    public string DirectoryPath { get; } = directory;
}
