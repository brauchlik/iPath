using iPath.Application.Admin;

namespace iPath.Infrastructure.Files;

public sealed class LegacyImagesShare(FileSettings settings) : ILegacyImagesShare
{
    public bool Enabled => settings.LegacyImagesFolder is not null;

    public bool Reachable => settings.LegacyImagesFolder is { } folder && Directory.Exists(folder);
}
