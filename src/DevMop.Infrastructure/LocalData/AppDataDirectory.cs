namespace DevMop.Infrastructure.LocalData;

public static class AppDataDirectory
{
    public static string GetDefaultPath()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            throw new InvalidOperationException("Local application data directory is unavailable.");
        return Path.Combine(local, "DevMop");
    }
}
