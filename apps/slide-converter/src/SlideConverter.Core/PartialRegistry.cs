namespace SlideConverter;

/// <summary>
/// The partial result files that are being written right now, listed in a small file in the app's data folder. A
/// partial file holds patient pixels; if the app dies, the next start deletes every file on the list.
/// </summary>
public sealed class PartialRegistry(string listFile)
{
    private readonly object _gate = new();

    /// <summary>A DICOM result is written into a folder with this ending ("~slideconv-xxxxxxxx.part.dicom") that is renamed when it is complete.</summary>
    public const string DicomPartialEnding = ".part.dicom";

    public void Add(string path)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(listFile)!);
                File.AppendAllLines(listFile, [path]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not being able to note the file must not stop the conversion.
            }
        }
    }

    public void Remove(string path)
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(listFile))
                {
                    return;
                }
                var rest = File.ReadAllLines(listFile).Where(l => !string.Equals(l, path, StringComparison.Ordinal)).ToArray();
                if (rest.Length == 0)
                {
                    File.Delete(listFile);
                }
                else
                {
                    File.WriteAllLines(listFile, rest);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>At start-up: deletes what an earlier run left behind. Returns how many files were deleted.</summary>
    public int DeleteLeftovers()
    {
        lock (_gate)
        {
            var deleted = 0;
            try
            {
                if (!File.Exists(listFile))
                {
                    return 0;
                }
                foreach (var line in File.ReadAllLines(listFile))
                {
                    try
                    {
                        if (line.Length > 0 && File.Exists(line))
                        {
                            File.Delete(line);
                            deleted++;
                        }
                        else if (line.Length > 0 && Directory.Exists(line) && IsDicomPartial(line))
                        {
                            Directory.Delete(line, true);
                            deleted++;
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                File.Delete(listFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return deleted;
        }
    }

    /// <summary>Only a folder this program made as a partial result is ever deleted from the list (the name is the proof; the list itself is only a hint).</summary>
    private static bool IsDicomPartial(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.StartsWith("~slideconv-", StringComparison.Ordinal) && name.EndsWith(DicomPartialEnding, StringComparison.Ordinal);
    }
}
