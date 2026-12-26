namespace PowderGif;

static class L
{
    public static volatile bool English;
    public static string T(string zh, string en) => English ? en : zh;
    public static string Title => T("粉末", "Powder") + "###PowderGif";
    public static string Description => T("幽灵套装 · 图片特效（无音乐）", "Ghost costume · Image effect (no audio)");
    public static bool NeedsSetup(string? language) => language is not ("zh" or "en");
}

static class Storage
{
    public static string Folder(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.GetFileName(full).Equals("PowderGif", StringComparison.OrdinalIgnoreCase)
            ? full : Path.Combine(full, "PowderGif");
    }

    public static string Relocate(string source, string oldFolder, string newFolder)
        => string.Equals(Path.GetDirectoryName(source), oldFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(newFolder, Path.GetFileName(source)) : source;

    public static void Check(string root)
    {
        foreach (var sub in new[] { "gallery", "cache" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, sub));
            using var probe = new FileStream(Path.Combine(folder.FullName, Guid.NewGuid() + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
            probe.WriteByte(0);
        }
    }
}
