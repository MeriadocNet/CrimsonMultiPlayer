using CDSE.Core.Saves;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
namespace CrimsonCoop.PanelApp;
internal static class StoryMigration
{
    internal static int Run(string run)
    {
        if(!Regex.IsMatch(run,@"\A[0-9a-f]{16}\z")) throw new InvalidDataException();
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CrimsonCoop","Mod");
        var dir=Path.Combine(root,"ServerData","Players",run,"Profile","AppData","Local","Pearl Abyss","CD","save");
        var account=Directory.GetDirectories(dir).Single();
        return ConvertSlots(account,Path.Combine(root,"StoryBackups",run));
    }
    internal static int ConvertSlots(string account,string backup)
    {
        static void Plain(string path) {
            for(var f=new DirectoryInfo(path);f!=null;f=f.Parent)
                if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        }
        Plain(account);
        if(!Regex.IsMatch(Path.GetFileName(account),@"\A[0-9]+\z")||Directory.Exists(backup))throw new InvalidDataException();
        var plan=new List<(string path,string next,string old,byte[] hash)>();
        foreach(var slot in Directory.GetDirectories(account,"slot*")){
            Plain(slot);
            if(!Regex.IsMatch(Path.GetFileName(slot),@"\Aslot[0-9]+\z"))throw new InvalidDataException();
            var file=Path.Combine(slot,"save.save");
            if(!File.Exists(file)||!File.Exists(Path.Combine(slot,"lobby.save")))throw new InvalidDataException();
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            var hash=SHA256.HashData(File.ReadAllBytes(file));
            var doc=SaveDocument.Open(file);
            if(SaveDocument.Done(doc.ReadQuestJournal())==40)continue;
            Directory.CreateDirectory(backup);Plain(backup);
            var old=Path.Combine(backup,Path.GetFileName(slot)+".save");
            File.Copy(file,old);
            if(!hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(old)))||!doc.CompleteStoryCopy(old+".next"))throw new InvalidDataException();
            plan.Add((file,old+".next",old,hash));
        }
        var done=new Stack<(string path,string old)>();
        try{
            foreach(var p in plan){
                if(!p.hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(p.path))))throw new InvalidDataException();
                File.Replace(p.next,p.path,null);
                done.Push((p.path,p.old));
            }
        }catch{
            foreach(var p in done)File.Copy(p.old,p.path,true);
            throw;
        }
        return done.Count;
    }
}
