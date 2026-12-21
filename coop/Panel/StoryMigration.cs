using CDSE.Core.Saves;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CrimsonCoop.PanelApp;

internal static class StoryMigration
{
    private static void Plain(string directory)
    {
        for (var info = new DirectoryInfo(directory); info != null; info = info.Parent)
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
    }

    internal static int Run(string run)
    {
        if (!Regex.IsMatch(run, @"\A[0-9a-f]{16}\z")) throw new InvalidDataException();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrimsonCoop", "Mod");
        var dir = Path.Combine(root, "ServerData", "Players", run, "Profile", "AppData", "Local", "Pearl Abyss", "CD", "save");
        Plain(dir);
        var account = Directory.GetDirectories(dir).Single();
        return ConvertSlots(account, Path.Combine(root, "QuestBackups", run));
    }

    private static byte[] Hash(string file)
    {
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException();
        using var stream = File.OpenRead(file);
        return SHA256.HashData(stream);
    }

    // Only run on the disposable profile pulled for this character, before
    // the personal save handoff. A failed plan prevents any slot from loading.
    internal static int ConvertSlots(string account, string backup)
    {
        Plain(account);
        if (!Regex.IsMatch(Path.GetFileName(account), @"\A[0-9]{1,20}\z") || Path.Exists(backup))
            throw new InvalidDataException();
        var plan = new List<(string File, string Lobby, string Next, string Old,
            byte[] Source, byte[] Pair, byte[] Updated, DateTime Stamp)>();
        foreach (var slot in Directory.GetDirectories(account))
        {
            Plain(slot);
            string name = Path.GetFileName(slot);
            if (!Regex.IsMatch(name, @"\Aslot[0-9]{1,10}\z")) throw new InvalidDataException();
            string file = Path.Combine(slot, "save.save"), lobby = Path.Combine(slot, "lobby.save");
            var stamp = File.GetLastWriteTimeUtc(file);
            var source = Hash(file);
            var pair = Hash(lobby);
            var doc = SaveDocument.Open(file);
            if (doc.AdventureComplete()) continue;

            var parent = Path.GetDirectoryName(backup)!;
            Plain(Path.GetDirectoryName(parent)!);
            Directory.CreateDirectory(parent);
            Plain(parent);
            Directory.CreateDirectory(backup);
            Plain(backup);
            string stored = Path.Combine(backup, name);
            Directory.CreateDirectory(stored);
            Plain(stored);
            var old = Path.Combine(stored, "save.save");
            var oldLobby = Path.Combine(stored, "lobby.save");
            File.Copy(file, old);
            File.Copy(lobby, oldLobby);
            if (!Hash(old).SequenceEqual(source) || !Hash(oldLobby).SequenceEqual(pair))
                throw new InvalidDataException();
            var next = Path.Combine(stored, "updated.tmp");
            if (!doc.CompleteAdventureCopy(next)) throw new InvalidDataException();
            File.SetLastWriteTimeUtc(next, stamp);
            plan.Add((file, lobby, next, old, source, pair, Hash(next), stamp));
        }
        var undo = new Stack<(string File, string Old, DateTime Stamp)>();
        try
        {
            foreach (var entry in plan)
            {
                if (File.GetLastWriteTimeUtc(entry.File) != entry.Stamp ||
                    !Hash(entry.File).SequenceEqual(entry.Source) || !Hash(entry.Lobby).SequenceEqual(entry.Pair) ||
                    !Hash(entry.Next).SequenceEqual(entry.Updated)) throw new InvalidDataException();
                File.Replace(entry.Next, entry.File, null);
                undo.Push((entry.File, entry.Old, entry.Stamp));
                File.SetLastWriteTimeUtc(entry.File, entry.Stamp);
                if (File.GetLastWriteTimeUtc(entry.File) != entry.Stamp ||
                    !Hash(entry.File).SequenceEqual(entry.Updated)) throw new InvalidDataException();
            }
        }
        catch
        {
            foreach (var entry in undo)
            {
                File.Copy(entry.Old, entry.File, true);
                File.SetLastWriteTimeUtc(entry.File, entry.Stamp);
            }
            throw;
        }
        return plan.Count;
    }
}
