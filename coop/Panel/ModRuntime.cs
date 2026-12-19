using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace CrimsonCoop.PanelApp;

internal static class ModRuntime
{
    private const string Manifest = "manifest.sha256";
    private static readonly string[] Required =
        ["python.exe", "python314.dll", "python314.zip", "python314._pth", "mod_profile.py", "cdmp.asi"];
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Item(ZipArchiveEntry Entry, string Hash);

    internal static string Ensure()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? env = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(local) || string.IsNullOrWhiteSpace(env)
            || !string.Equals(local, Path.TrimEndingDirectorySeparator(env), StringComparison.OrdinalIgnoreCase)
            || local.Contains(@"\ServerData\", StringComparison.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("CRIMSON_WORLD_ROLE") != null
            || Environment.GetEnvironmentVariable("CRIMSON_PLAYER_ADDRESS") != null
            || Environment.GetEnvironmentVariable("CRIMSON_PLAYER_NAME") != null)
            throw new IOException("请从普通 Steam 游戏窗口进入联机，无法确认当前用户的本地目录。");
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("CrimsonCoop.ModRuntime.zip")
            ?? throw new InvalidDataException("联机运行库未打包，请重新安装完整 MOD。");
        return Extract(resource, local);
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("联机运行库文件或路径校验失败，已保留原有文件。");
    }

    private static void Plain(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        Require((attributes & FileAttributes.ReparsePoint) == 0 &&
                attributes.HasFlag(FileAttributes.Directory) == directory);
    }

    private static string Folder(string parent, string name)
    {
        Plain(parent, true);
        string path = Path.Combine(parent, name);
        Directory.CreateDirectory(path);
        Plain(path, true);
        return path;
    }

    private static void CheckName(string name)
    {
        string[] parts = name.Split('/');
        Require(name.Length <= 220 && parts.Length <= 12 &&
                !parts[0].Equals("ServerData", StringComparison.OrdinalIgnoreCase));
        foreach (string part in parts)
        {
            Require(part.Length > 0 && part[^1] is not ('.' or ' ') &&
                    part.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '+' or '.' or ' '));
            string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            Require(stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
                    !(stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsAsciiDigit(stem[3])));
        }
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        byte[] bytes = new byte[checked((int)entry.Length)];
        stream.ReadExactly(bytes);
        Require(stream.ReadByte() == -1);
        return bytes;
    }

    private static Dictionary<string, Item> Inventory(ZipArchive zip, HashSet<string> folders)
    {
        Require(zip.Entries.Count is > 0 and <= 1024);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName;
            CheckName(name);
            int attributes = entry.ExternalAttributes;
            Require((attributes & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
                    ((attributes >> 16) & 0xf000) is 0 or 0x8000 &&
                    entry.Length is >= 0 and <= 32 * 1024 * 1024 &&
                    (total += entry.Length) <= 96 * 1024 * 1024 &&
                    entries.TryAdd(name, entry) && !folders.Contains(name));
            for (int i = name.IndexOf('/'); i >= 0; i = name.IndexOf('/', i + 1))
            {
                string folder = name[..i];
                Require(!entries.ContainsKey(folder) &&
                        (!folders.TryGetValue(folder, out string? known) || known == folder));
                folders.Add(folder);
            }
        }
        Require(Required.All(name => entries.TryGetValue(name, out var e) && e.FullName == name && e.Length > 0));
        var manifest = zip.GetEntry(Manifest) ?? throw new InvalidDataException("缺少联机运行库校验清单。");
        Require(manifest.Length is > 0 and <= 512 * 1024);
        byte[] body = Read(manifest);
        var files = new Dictionary<string, Item>(StringComparer.Ordinal)
        {
            [Manifest] = new(manifest, Convert.ToHexString(SHA256.HashData(body)))
        };
        using var lines = new StringReader(Utf8.GetString(body).TrimStart('\uFEFF'));
        while (lines.ReadLine() is { } line)
        {
            Require(line.Length > 66 && line[64..66] == "  " && line[..64].All(char.IsAsciiHexDigit));
            string name = line[66..];
            Require(entries.TryGetValue(name, out var entry) && entry.FullName == name &&
                    files.TryAdd(name, new(entry, line[..64].ToUpperInvariant())));
        }
        Require(files.Count == entries.Count);
        return files;
    }

    private static bool Matches(string path, Item item)
    {
        Plain(path, false);
        using var file = File.OpenRead(path);
        return file.Length == item.Entry.Length && Convert.ToHexString(SHA256.HashData(file)) == item.Hash;
    }

    private static void Verify(string root, Dictionary<string, Item> files, HashSet<string> folders)
    {
        int verified = 0;
        void Visit(string directory, string prefix)
        {
            Plain(directory, true);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = prefix + Path.GetFileName(path);
                if (name == "ServerData")
                {
                    // Older sessions may hold isolated player data here. Never traverse their saves.
                    Plain(path, true);
                    foreach (string child in Directory.EnumerateFileSystemEntries(path))
                    {
                        Require(Path.GetFileName(child) == "Players");
                        Plain(child, true);
                    }
                }
                else if (folders.TryGetValue(name, out string? expected) && name == expected)
                    Visit(path, name + "/");
                else
                {
                    Require(files.TryGetValue(name, out var item) && Matches(path, item));
                    verified++;
                }
            }
        }
        Visit(root, "");
        Require(verified == files.Count);
    }

    // Separate the resource and destination for tests. The panel never takes either from user input.
    internal static string Extract(Stream resource, string local)
    {
        Require(resource.CanSeek && resource.Length is > 0 and <= 96 * 1024 * 1024 &&
                Path.IsPathFullyQualified(local) && !local.StartsWith(@"\\") && Path.GetFullPath(local) == local);
        resource.Position = 0;
        string version = Convert.ToHexStringLower(SHA256.HashData(resource))[..12];
        resource.Position = 0;
        using var zip = new ZipArchive(resource, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: Utf8);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = Inventory(zip, folders);
        var parents = new Stack<string>();
        for (DirectoryInfo? dir = new(local); dir != null; dir = dir.Parent) parents.Push(dir.FullName);
        foreach (string ancestor in parents) Plain(ancestor, true);
        string parent = Folder(Folder(local, "CrimsonCoop"), "Mod");
        string root = Path.Combine(parent, version);
        if (!Directory.Exists(root))
        {
            string scratch = Folder(parent, ".unpack-" + Guid.NewGuid().ToString("N"));
            var created = new List<(string Path, Item Item)>();
            try
            {
                foreach (string folder in folders.OrderBy(s => s.Length))
                {
                    string path = Path.Combine(scratch, folder);
                    Folder(Path.GetDirectoryName(path)!, Path.GetFileName(path));
                }
                foreach (var (name, item) in files)
                {
                    byte[] bytes = Read(item.Entry);
                    Require(Convert.ToHexString(SHA256.HashData(bytes)) == item.Hash);
                    string path = Path.Combine(scratch, name);
                    Plain(Path.GetDirectoryName(path)!, true);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    output.Write(bytes);
                    created.Add((path, item));
                }
                Verify(scratch, files, folders);
                try { Directory.Move(scratch, root); }
                catch (IOException) when (Directory.Exists(root)) { /* Check the concurrent installation below. */ }
            }
            finally
            {
                if (Directory.Exists(scratch))
                {
                    // Never recursively delete a tree. Only discard our own matching temporary files.
                    try
                    {
                        Plain(scratch, true);
                        foreach (string folder in folders.OrderBy(s => s.Length))
                            Plain(Path.Combine(scratch, folder), true);
                        foreach (var (path, item) in created)
                            if (Matches(path, item)) File.Delete(path);
                        foreach (string folder in folders.OrderByDescending(s => s.Length))
                            Directory.Delete(Path.Combine(scratch, folder));
                        Directory.Delete(scratch);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
                }
            }
        }
        Plain(parent, true);
        Verify(root, files, folders);
        return root;
    }
}
