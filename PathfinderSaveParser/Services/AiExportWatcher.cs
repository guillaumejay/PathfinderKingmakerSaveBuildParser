namespace PathfinderSaveParser.Services;

/// <summary>Exports the newest save of a folder (or a single save) each time it changes.</summary>
public sealed class AiExportWatcher(string source, string outputDirectory)
{
    private (string Path, DateTime Modified)? _exported;

    /// <summary>Returns the exported save, or null when there is nothing new.</summary>
    public async Task<string?> CheckAsync()
    {
        var save = Directory.Exists(source) ? SaveFileExtractor.FindLatestSaveFile(source) : source;
        if (save == null || !File.Exists(save))
            return null;

        var current = (save, File.GetLastWriteTimeUtc(save));
        if (current == _exported)
            return null;

        await AiExport.WriteAsync(save, outputDirectory);
        // Only remembered after a success, so a save still being written is retried at the next check.
        _exported = current;
        return save;
    }
}
