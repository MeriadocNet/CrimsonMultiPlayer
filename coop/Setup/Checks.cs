using System;
using System.IO;
using System.Linq;
class Checks {
 static void Assert(bool ok){if(!ok)throw new Exception("Check failed");}
 static void Main(){
    var dirs=Setup.Find();
    Console.WriteLine("Detected: "+string.Join(", ",dirs));
    var game=dirs.Select(p=>Path.Combine(Setup.Bin(p),"CrimsonDesert.exe")).First(File.Exists);
    string temp=Path.Combine(Path.GetTempPath(),"CoopSetup-"+Guid.NewGuid().ToString("N"));
    string bin=Path.Combine(temp,"bin64");
    Directory.CreateDirectory(bin);
    try{
      var root=Path.Combine(temp,"DMM");
      string manager=Setup.PrepareManager(root);
      Assert(File.Exists(manager)&&Directory.GetFiles(Path.Combine(root,"Import"),"*.zip").Length==1);
      Assert(manager==Setup.PrepareManager(root));
      Assert(Setup.ManagerNotice(manager).Contains(manager) &&
             Setup.ManagerNotice(manager).Contains(Setup.CceArchive(manager)) &&
             File.Exists(Setup.CceArchive(manager)));
      Console.WriteLine("PASS completion notice uses actual DMM executable and CCE archive");
      Setup.SyncPlugin(root,false);
      Setup.SyncPlugin(root,false);
      var plugin=Path.Combine(root,"mods","CrimsonMultiPlayer","CrimsonCoop.asi");
      Assert(Setup.Hash(plugin)==Release.Files["CrimsonCoop.asi"]);
      var meta=Path.Combine(Path.GetDirectoryName(plugin),"mod.json");
      var current=File.ReadAllText(meta);
      Assert(current.Contains("0.2.2.4090"));
      foreach(var previous in new[]{"1.0.1.4090","0.2.1.4090"}){
        File.WriteAllText(meta,current.Replace("0.2.2.4090",previous));
        Setup.SyncPlugin(root,false);
        Assert(File.ReadAllText(meta)==current);
      }
      Console.WriteLine("PASS previous DMM metadata upgrade to 0.2.2");
      Setup.SyncPlugin(root,true);
      Assert(!File.Exists(plugin));
      Console.WriteLine("PASS DMM multiplayer ASI install, hash, reuse and removal");
      File.AppendAllText(manager,"modified");
      bool blocked=false;
      try{Setup.PrepareManager(root);}catch(IOException){blocked=true;}
      Assert(blocked);
      Console.WriteLine("PASS pinned portable DMM, CCE inbox, reuse and changed manager refusal");
      File.Copy(game,Path.Combine(bin,"CrimsonDesert.exe"));
      string legacy=Path.Combine(game.Substring(0,game.LastIndexOf(Path.DirectorySeparatorChar)),"CrimsonCoop");
      if(File.Exists(Path.Combine(legacy,"installed.json"))){
        var dest=Path.Combine(bin,"CrimsonCoop");
        Directory.CreateDirectory(dest,Directory.GetAccessControl(legacy));
        foreach(var name in Setup.Names.Concat(new[]{"installed.json"})){
          bool top=name.EndsWith(".asi")||name=="winmm.dll";
          File.Copy(Path.Combine(top?Path.GetDirectoryName(game):legacy,name),Path.Combine(top?bin:dest,name));
        }
        Setup.Apply(temp,1);
        Setup.Apply(temp,2);
        Console.WriteLine("PASS old receipt migration");
      }
      Setup.Apply(temp,0);
      Setup.Apply(bin,1);
      var dll=Path.Combine(bin,"winmm.dll");
      var panel=Path.Combine(bin,"CrimsonCoop","CoopPanel.exe");
      Assert(Setup.Hash(panel)==Release.Files["CoopPanel.exe"]);
      Setup.Apply(temp,2);
      Assert(!File.Exists(dll)&&!Directory.Exists(Path.GetDirectoryName(panel)));
      File.WriteAllText(dll,"synthetic third party loader");
      string original=Setup.Hash(dll);
      bool cancelled=false;
      try{Setup.Apply(temp,0,(path,sha)=>false);}catch(IOException){cancelled=true;}
      Assert(cancelled&&!File.Exists(panel)&&Setup.Hash(dll)==original);
      Setup.Apply(temp,0,(path,sha)=>path==dll&&sha==original);
      Setup.Apply(temp,1);
      Assert(Setup.Hash(dll)==original);
      File.AppendAllText(dll,"new release");
      string changed=Setup.Hash(dll);
      Setup.Apply(temp,1,(path,sha)=>sha==changed);
      Setup.Apply(temp,2);
      Assert(Setup.Hash(dll)==changed&&!File.Exists(panel));
      Console.WriteLine("PASS custom loader consent, cancel, update, changed release and uninstall");
      File.Delete(dll);
      Setup.Apply(temp,0);
      File.WriteAllText(Path.Combine(bin,"extra.asi"),"other plugin");
      Setup.Apply(temp,2);
      Assert(File.Exists(dll));
      Setup.Apply(temp,0);
      File.AppendAllText(panel,"changed");
      bool failed=false;
      try{Setup.Apply(temp,1);}catch(IOException){failed=true;}
      Assert(failed);
      Setup.Apply(temp,2);
      Assert(File.Exists(panel)&&File.Exists(dll)&&File.Exists(Path.Combine(bin,"extra.asi")));
      Console.WriteLine("PASS install, update, removal, shared loader and conflict handling");
    }finally{Directory.Delete(temp,true);}
 }
}
