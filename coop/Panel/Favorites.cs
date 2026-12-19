using System.Text.Json;

namespace CrimsonCoop.PanelApp;

internal sealed record Favorite(string Address, string Note, string Name)
{
    public override string ToString() => Note.Length == 0 ? Address : $"{Note}  ·  {Address}";
}

// Saving or deleting a favorite must never change the server certificate record.
internal sealed class Favorites(string directory)
{
    private readonly string file = Path.Combine(directory, "servers.json");
    internal Favorite[] Entries { get; private set; } = [];
    private bool readable = true;

    internal void Load()
    {
        readable = false;
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 1_000_000)
                throw new InvalidDataException();
            var items = JsonSerializer.Deserialize<Favorite[]>(stream);
            if (items is null || items.Length > 256 || items.Any(x =>
                x?.Address is null || !Bridge.ValidEndpoint(x.Address) ||
                x.Name is null || !Bridge.ValidName(x.Name) ||
                x.Note is null || x.Note.Length > 60 || x.Note.Any(char.IsControl)))
                throw new InvalidDataException();
            Entries = items;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        readable = true;
    }

    internal string? Save(Favorite item, int selected)
    {
        int match = Array.FindIndex(Entries, entry => Bridge.SameServer(entry.Address,item.Address));
        if (match >= 0 && selected != match)
            return "地址已在列表中，请先选中该服务器再编辑。";
        if (selected < 0 && Entries.Length >= 256)
            return "已保存 256 个服务器，请先删除不需要的条目。";
        return Write([item, .. Entries.Where((_, i) => i != selected)]);
    }

    internal string? Remove(int selected) => Write([.. Entries.Where((_, i) => i != selected)]);

    private string? Write(Favorite[] items)
    {
        if (!readable)
            return "请先检查或备份并移走 CrimsonCoop 目录中的 servers.json，再重启面板。";
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(items));
            File.Move(temp, file, true);
            Entries = items;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return "无法写入服务器列表，请检查目录权限和可用空间。";
        }
    }
}
