using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
[assembly: AssemblyTitle("CrimsonCoop 联机 MOD 管理器")]
[assembly: AssemblyVersion("0.2.2.4090")]
[assembly: AssemblyInformationalVersion("0.2.2-4090 (Pending testing)")]

public class Receipt {
 public string Format {get;set;}
 public bool? AddedLoader {get;set;}
 public Dictionary<string,string> Files {get;set;}
}
static class Setup {
 public static readonly string[] Names={"CoopPanel.exe","Install-Mod.ps1","NOTICES.txt","CrimsonCoop.asi","winmm.dll"};
 const string Build="0B51531CCD56E3699C6AEE3101171CA3379A506ED5857308C35D35FB7859FE1E";
 const string Game="CrimsonDesert.exe";
 public static string Bin(string path){
    var d=new DirectoryInfo(path);
    return d.Name.Equals("bin64",StringComparison.OrdinalIgnoreCase)?d.FullName:Path.Combine(d.FullName,"bin64");
 }
 public static IEnumerable<string> Libraries(string steam){
    yield return steam;
    var vdf=Path.Combine(steam,"steamapps","libraryfolders.vdf");
    if(!File.Exists(vdf))yield break;
    foreach(Match m in Regex.Matches(File.ReadAllText(vdf),"(?im)^\\s*\"(?:path|[0-9]+)\"\\s*\"([A-Z]:[\\\\/][^\"]+)\""))
        yield return m.Groups[1].Value.Replace(@"\\",@"\");
 }
 public static string[] Find(){
    var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    Action<string> add=p=>{if(!String.IsNullOrWhiteSpace(p)&&File.Exists(Path.Combine(p,"bin64",Game)))found.Add(Path.GetFullPath(p));};
    foreach(var hive in new[]{"HKEY_LOCAL_MACHINE","HKEY_CURRENT_USER"})
      foreach(var prefix in new[]{@"\SOFTWARE\",@"\SOFTWARE\WOW6432Node\"}){
       try {
        add(Registry.GetValue(hive+prefix+@"Microsoft\Windows\CurrentVersion\Uninstall\Steam App 3321460","InstallLocation",null) as string);
        var root=Registry.GetValue(hive+prefix+@"Valve\Steam",hive=="HKEY_CURRENT_USER"?"SteamPath":"InstallPath",null) as string;
        if(String.IsNullOrEmpty(root))continue;
        foreach(var lib in Libraries(root)){
          var apps=Path.Combine(lib,"steamapps");
          var acf=Path.Combine(apps,"appmanifest_3321460.acf");
          string name="Crimson Desert";
          if(File.Exists(acf)){
            var m=Regex.Match(File.ReadAllText(acf),"(?i)\"installdir\"\\s*\"([^\"\\\\/:]+)\"");
            if(m.Success && m.Groups[1].Value!=".." && m.Groups[1].Value!=".")name=m.Groups[1].Value;
          }
          add(Path.Combine(apps,"common",name));
        }
       }catch(Exception){ /* An unavailable library must not block manual selection. */ }
      }
    return found.ToArray();
 }
 static void Require(bool ok,string msg){if(!ok)throw new IOException(msg);}
 static void Safe(string dir){
    Require(Regex.IsMatch(dir,@"^[A-Za-z]:\\"),"请选择本地游戏目录。");
    for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)
      Require(d.Exists&&(d.Attributes&FileAttributes.ReparsePoint)==0,"无效目录或链接 "+d.FullName);
 }
 public static string Hash(string path){
    var f=new FileInfo(path);
    Require(f.Exists && f.Length>0 && (f.Attributes&FileAttributes.ReparsePoint)==0,"文件缺失或异常 "+f.Name);
    using(var sha=SHA256.Create())using(var input=File.OpenRead(path))
       return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
 }
 public static string ManagerFor(string game){
    if(!String.IsNullOrEmpty(game)){
      var manifest=Path.Combine(Bin(game),"dmm","manifest.tsv");
      if(File.Exists(manifest)&&new FileInfo(manifest).Length<4000000){
        foreach(var line in File.ReadLines(manifest)){
          var fields=line.Split('\t');
          if(fields.Length!=3||fields[0]!="file")continue;
          var path=fields[2].Replace('/','\\');
          var i=path.IndexOf(@"\mods\Character Creator Enhanced - Barber\",StringComparison.OrdinalIgnoreCase);
          if(i<2)continue;
          var root=Path.GetFullPath(path.Substring(0,i)+"\\");
          Safe(root);
          var exe=Path.Combine(root,"DMM.exe");
          if(File.Exists(exe)&&Hash(exe)=="1E22366D945311F206CB3F281851F315C0FE6B522F49134DF2B8066F8DEEA807")
             return root;
          break;
        }
      }
    }
    return ManagerHome;
 }
 public static void SyncPlugin(string root,bool remove){
    var mods=Path.Combine(root,"mods");
    var folder=Path.Combine(mods,"CrimsonMultiPlayer");
    if(remove&&!Directory.Exists(folder))return;
    Safe(root);Directory.CreateDirectory(mods);Safe(mods);
    var plugin=Path.Combine(folder,"CrimsonCoop.asi");
    var record=Path.Combine(folder,"installed.sha256");
    var meta=Path.Combine(folder,"mod.json");
    var title="{\"modinfo\":{\"title\":\"CrimsonMultiPlayer\",\"author\":\"MeriadocNet\",\"version\":\"1.0.1.4090\",\"description\":\"Multiplayer for 4090. Requires the matching CoopPanel installation.\"}}";
    var previousTitle=title;
    var campTitle=title.Replace("1.0.1.4090","0.2.1.4090");
    title=title.Replace("1.0.1.4090","0.2.2.4090");
    bool present=Directory.Exists(folder);
    if(present){
       Safe(folder);
       Require(File.Exists(record)&&new FileInfo(record).Length<=128&&Hash(plugin)==File.ReadAllText(record).Trim()
          &&new[]{title,campTitle,previousTitle}.Contains(File.ReadAllText(meta))&&Directory.GetFileSystemEntries(folder).Length==3,"DMM 联机目录已变更，保留原文件。");
       if(!remove&&Hash(plugin)==Release.Files["CrimsonCoop.asi"]&&File.ReadAllText(meta)==title)return;
    }
    var work=Path.Combine(root,".coop-"+Guid.NewGuid().ToString("N"));
    var prior=work+"-previous";
    if(!remove){
       Directory.CreateDirectory(work);
       using(var source=Payload("CrimsonCoop.asi"))using(var writer=File.Create(Path.Combine(work,"CrimsonCoop.asi")))source.CopyTo(writer);
       Require(Hash(Path.Combine(work,"CrimsonCoop.asi"))==Release.Files["CrimsonCoop.asi"],"DMM 插件校验失败");
       File.WriteAllText(Path.Combine(work,"installed.sha256"),Release.Files["CrimsonCoop.asi"]);
       File.WriteAllText(Path.Combine(work,"mod.json"),title);
    }
    if(present)Directory.Move(folder,prior);
    try{if(!remove)Directory.Move(work,folder);}
    catch{if(present)Directory.Move(prior,folder);throw;}
    if(present){
       foreach(var name in new[]{"mod.json","installed.sha256","CrimsonCoop.asi"})File.Delete(Path.Combine(prior,name));
       Directory.Delete(prior);
    }
 }
 public static string CceArchive(string exe){
    return Path.Combine(Path.GetDirectoryName(exe),"Import","CCE-Barber-9.1.51.zip");
 }
 public static string ManagerNotice(string exe){
    return "DMM 管理器位置\r\n"+exe+"\r\n\r\nCCE 导入包位置\r\n"+CceArchive(exe)+
      "\r\n\r\n首次使用请将 ZIP 拖入 DMM，启用 Character Creator Enhanced、CharacterCreator.asi 和 CrimsonCoop.asi 后应用。已导入的玩家无需重复导入。";
 }
 public static string PrepareManager(string root){
    // DMM is portable. Give it a separate import folder, outside Steam and existing DMM installations.
    Directory.CreateDirectory(root); Safe(root);
    var inbox=Path.Combine(root,"Import");
    Directory.CreateDirectory(inbox); Safe(inbox);
    var exe=Path.Combine(root,"DMM.exe");
    var zip=CceArchive(exe);
    var files=new[]{
      new[]{exe,"DMM.exe","1E22366D945311F206CB3F281851F315C0FE6B522F49134DF2B8066F8DEEA807"},
      new[]{zip,"CCE.zip","A52F546FAFA0E7812B4E8635DF91EEFA2F5AE32F996CA7CF74CE4A12B3F61481"}};
    var added=new Stack<string[]>();
    try{
      foreach(var spec in files){
        var dest=spec[0];
        if(!File.Exists(dest)){
          var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
          try{
            using(var source=Payload(spec[1]))using(var writer=new FileStream(temp,FileMode.CreateNew))source.CopyTo(writer);
            Require(Hash(temp)==spec[2],"内置组件校验失败 "+spec[1]);
            File.Move(temp,dest);added.Push(spec);
          }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        Require(Hash(dest)==spec[2],"已存在不同版本，请先核对 "+dest);
      }
    }catch{
      foreach(var spec in added)if(File.Exists(spec[0])&&Hash(spec[0])==spec[2])File.Delete(spec[0]);
      throw;
    }
    return exe;
 }
 public static string ManagerHome {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CrimsonMultiPlayer","DMM-5.6.5");}}
 static Stream Payload(string name){return typeof(Setup).Assembly.GetManifestResourceStream(name);}
 public static string Apply(string path,int op,Func<string,string,bool> share=null){
    var bin=Bin(path);
    Safe(bin);
    var folder=Path.Combine(bin,"CrimsonCoop");
    Func<string,string> target=n=>Path.Combine(n=="winmm.dll"||n.EndsWith(".asi")?bin:folder,n);
    var receipt=target("installed.json");
    var game=Path.Combine(bin,Game);
    if(op!=2)Require(Hash(game)==Build,"仅支持 Steam 版 1.0.0.4090。请检查游戏版本。");
    foreach(var name in new[]{"CrimsonDesert","CoopPanel"})
      foreach(var p in Process.GetProcessesByName(name))using(p){
        if(p.HasExited)continue;
        var exe=p.MainModule.FileName;
        Require(!new[]{game,target("CoopPanel.exe")}.Contains(exe,StringComparer.OrdinalIgnoreCase),"请先退出游戏和联机面板。");
      }
    var me=WindowsIdentity.GetCurrent().User;
    var json=new JavaScriptSerializer();
    var old=new Dictionary<string,string>();
    var owned=!File.Exists(target("winmm.dll"));
    var hashes=new Dictionary<string,string>(Release.Files);
    bool shared=false;
    if(op!=0){
      Safe(folder);
      var rules=Directory.GetAccessControl(folder).GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
      Require(rules.Any()&&!rules.Any(x=>x.AccessControlType==AccessControlType.Allow&&!x.IdentityReference.Equals(me)),"安装目录权限异常。请使用原 Windows 账户。");
      Require(new FileInfo(receipt).Length<=4096,"安装记录异常。");
      old["installed.json"]=Hash(receipt);
      var state=json.Deserialize<Receipt>(File.ReadAllText(receipt));
      Require(state!=null&&state.Format=="CrimsonCoop-1"&&state.AddedLoader.HasValue&&state.Files!=null&&Names.All(n=>state.Files.ContainsKey(n)&&Regex.IsMatch(state.Files[n],"^[0-9a-fA-F]{64}$")),"安装记录无效。");
      owned=state.AddedLoader.Value;
      foreach(var n in Names)old[n]=state.Files[n].ToUpperInvariant();
      if(owned)Require(old["winmm.dll"]==Release.Files["winmm.dll"],"加载器记录异常。");
    }else{
      Require(!Directory.Exists(folder)&&!File.Exists(target("CrimsonCoop.asi")),"已有安装或同名文件，请先核对。");
    }
    if(op!=2&&!owned){
      var loader=target("winmm.dll");
      var actual=Hash(loader);
      shared=actual!=Release.Files["winmm.dll"];
      if(shared&&(op==0||old["winmm.dll"]!=actual)){
        Require(share!=null&&share(loader,actual),"已取消。现有加载器和其他 MOD 未改动。");
      }
      Require(Hash(loader)==actual,"加载器发生变化，请重新检查。");
      hashes["winmm.dll"]=actual;
      if(op==1)old["winmm.dll"]=actual;
    }
    var keep=new List<string>();
    if(op!=0) foreach(var n in Names){
       if(op==2&&(!File.Exists(target(n))||n=="winmm.dll"&&!owned)){keep.Add(n);continue;}
       if(op==2&&n=="winmm.dll"&&Hash(target(n))!=old[n]){keep.Add(n);continue;}
       if(Hash(target(n))!=old[n]){
         Require(op==2,"文件已被修改，取消更新 "+n);
         keep.Add(n);
       }
    }
    if(op==2 && keep.Contains("CrimsonCoop.asi"))keep.Add("winmm.dll");
    if(op==2 && Directory.EnumerateFileSystemEntries(bin).Any(p=>!p.Equals(target("CrimsonCoop.asi"),StringComparison.OrdinalIgnoreCase)&&
       (p.EndsWith(".asi",StringComparison.OrdinalIgnoreCase)||new[]{"scripts","plugins"}.Contains(Path.GetFileName(p),StringComparer.OrdinalIgnoreCase))))keep.Add("winmm.dll");
    var stage=Path.Combine(bin,".CrimsonCoop-"+Guid.NewGuid().ToString("N"));
    var acl=new DirectorySecurity();
    acl.SetAccessRuleProtection(true,false);
    acl.AddAccessRule(new FileSystemAccessRule(me,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
    Directory.CreateDirectory(stage,acl);
    var undo=new Stack<Action>();
    var cleanup=new List<string>();
    bool complete=false;
    try{
      if(op==0){
        Directory.CreateDirectory(folder,acl);
        undo.Push(()=>Directory.Delete(folder,false));
      }
      foreach(var name in Names.Concat(new[]{"installed.json"})){
        var n=name;
        if(n=="winmm.dll"&&op!=2&&(!owned||op==1)||keep.Contains(n))continue;
        var file=target(n);
        var tmp=Path.Combine(stage,n);
        var prior=tmp+".old";
        if(op!=2){
          cleanup.Add(tmp);
          if(n=="installed.json"){
            Require(Hash(target("winmm.dll"))==hashes["winmm.dll"],"加载器已变化，取消安装。");
            File.WriteAllText(tmp,json.Serialize(new Receipt{Format="CrimsonCoop-1",AddedLoader=owned,Files=hashes}));
          }
          else{
            using(var stream=Payload(n))using(var output=new FileStream(tmp,FileMode.CreateNew))stream.CopyTo(output);
            Require(Hash(tmp)==Release.Files[n],"安装包校验失败 "+n);
          }
        }
        if(op!=0){
          Require(Hash(file)==old[n],"文件发生变化，已中止 "+n);
          File.Move(file,prior);
          undo.Push(()=>File.Move(prior,file));
        }
        if(op!=2){
          var expected=Hash(tmp);
          File.Move(tmp,file);
          undo.Push(()=>{if(Hash(file)==expected)File.Move(file,tmp);});
          Require(Hash(file)==expected,"写入校验失败 "+n);
        }
      }
      complete=true;
    }finally{
      if(!complete)while(undo.Count>0)undo.Pop()();
      foreach(var tmp in cleanup)if(File.Exists(tmp))File.Delete(tmp);
      foreach(var pair in old){
        var prev=Path.Combine(stage,pair.Key+".old");
        if(File.Exists(prev)&&Hash(prev)==pair.Value)File.Delete(prev);
      }
      Directory.Delete(stage,false);
    }
    if(op==2&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
    return op==2?"卸载完成，已保留存档。"+(keep.Count==0?"":" 保留文件 "+String.Join("、",keep.Distinct())):
         (op==0?"安装":"更新")+(shared?"完成。已保留原加载器，请从 Steam 启动并确认显示模式选择窗口。":"完成。请从 Steam 启动游戏，联机前关闭云同步。");
 }
}
class Manager:Form {
 ComboBox paths=new ComboBox();
 Label state=new Label();
 Button install,update,remove,browse;
 bool busy;
 [STAThread] static void Main(){Application.EnableVisualStyles();Application.Run(new Manager());}
 Button Btn(string title,int x,int y,int width,Color bg,EventHandler click){
    var b=new Button{Text=title,Location=new Point(x,y),Size=new Size(width,44),ForeColor=Color.White,BackColor=bg,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
    b.FlatAppearance.BorderSize=0;b.Click+=click;Controls.Add(b);return b;
 }
 Label Caption(string text,int y,int size,Color color){
    var l=new Label{Text=text,Location=new Point(30,y),Size=new Size(580,42),Font=new Font("Microsoft YaHei UI",size),ForeColor=color};
    Controls.Add(l);return l;
 }
 public Manager(){
    Text="CrimsonMultiPlayer 0.2.2  ·  联机 MOD 管理器（待测试）";
    Font=new Font("Microsoft YaHei UI",10);AutoScaleMode=AutoScaleMode.Dpi;
    ClientSize=new Size(640,462);BackColor=Color.FromArgb(25,30,37);
    StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;
    var gold=Color.FromArgb(235,197,129);var slate=Color.FromArgb(61,73,88);
    Caption("CRIMSON COOP     /     STEAM   4090     /     0.2.2   待测试",24,10,gold);
    Caption("红色沙漠   联机 MOD",55,20,Color.White);
    Caption("Steam 游戏目录",120,10,Color.LightGray);
    paths.SetBounds(32,158,465,34);paths.DropDownStyle=ComboBoxStyle.DropDownList;paths.DropDownWidth=600;
    paths.SelectedIndexChanged+=delegate{RefreshState();};Controls.Add(paths);
    browse=Btn("浏览…",510,150,98,slate,delegate{
       using(var pick=new FolderBrowserDialog{Description="选择游戏目录或 bin64",ShowNewFolderButton=false}){
         if(pick.ShowDialog()!=DialogResult.OK)return;
         var dir=pick.SelectedPath;
         if(!paths.Items.Contains(dir))paths.Items.Add(dir);
         paths.SelectedItem=dir;RefreshState();
       }
    });
    state=Caption("正在查找 Steam 游戏库…",212,10,gold);state.Height=56;
    install=Btn("安装",32,272,179,Color.FromArgb(153,61,49),delegate{Run(0);});
    update=Btn("更新",229,272,179,Color.FromArgb(34,113,105),delegate{Run(1);});
    remove=Btn("卸载",426,272,182,slate,delegate{Run(2);});
    Btn("打开 DMM 5.6.5    ·    CCE Barber 9.1.51",32,333,576,slate,delegate{
      if(busy)return;
      try{OpenManager(Setup.PrepareManager(Setup.ManagerFor(paths.Text)));}catch(Exception ex){MessageBox.Show(this,ex.Message);}
    });
    Caption("首次请把打开文件夹中选中的 ZIP 拖到 DMM 导入，再应用模组。",393,9,Color.LightGray);
    FormClosing+=delegate(object o,FormClosingEventArgs e){if(busy)e.Cancel=true;};
    RefreshState();
    Shown+=async delegate{
       busy=true;paths.Enabled=browse.Enabled=false;
       var dirs=await Task.Run(()=>Setup.Find());
       busy=false;paths.Enabled=browse.Enabled=true;
       paths.Items.AddRange(dirs);
       if(dirs.Length>0)paths.SelectedIndex=0;
       RefreshState();
    };
 }
 void RefreshState(){
    string path=paths.Text;
    bool found=path!=""&&File.Exists(Path.Combine(Setup.Bin(path),"CrimsonDesert.exe"));
    bool has=path!=""&&File.Exists(Path.Combine(Setup.Bin(path),"CrimsonCoop","installed.json"));
    install.Enabled=found&&!has;update.Enabled=found&&has;remove.Enabled=has;
    state.Text=has?"检测到已安装的联机 MOD，可更新或卸载。":found?"已找到游戏，点击安装即可。":"未找到游戏，请点击「浏览」选择 Crimson Desert 文件夹。";
 }
 bool ConfirmLoader(string path,string hash){
    var info=FileVersionInfo.GetVersionInfo(path);
    var description=String.IsNullOrWhiteSpace(info.ProductName)?"未标明产品":info.ProductName;
    string prompt="其他 MOD 已使用此文件。安装器不会替换或删除它。\n\n"+path+"\n"+description+"   "+info.FileVersion+
      "\nSHA-256  "+hash+"\n\n仅在你信任该文件且确认它能加载 bin64 下的 x64 ASI 插件时选择「是」。否则请选择「否」并向原 MOD 作者确认。\n\n是否保留现有加载器，仅安装联机组件？";
    return (bool)Invoke(new Func<bool>(()=>MessageBox.Show(this,prompt,"共用现有 ASI 加载器",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes));
 }
 void OpenManager(string exe){
    var root=Path.GetDirectoryName(exe);
    var zip=Setup.CceArchive(exe);
    if(!Process.GetProcessesByName("DMM").Any())
        Process.Start(new ProcessStartInfo(exe){WorkingDirectory=root,UseShellExecute=false});
    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+zip+"\""){UseShellExecute=false});
 }
 async void Run(int op){
    if(busy)return;
    if(op==2&&MessageBox.Show(this,"卸载选定目录中的联机 MOD？存档和个人设置将保留。",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
    var path=paths.Text;
    busy=true;paths.Enabled=browse.Enabled=install.Enabled=update.Enabled=remove.Enabled=false;
    state.Text="正在核对文件并处理，请稍候…";
    string message;
    try{
      var home=Setup.ManagerFor(path);
      var manager=op==2?null:await Task.Run(()=>Setup.PrepareManager(home));
      message=await Task.Run(()=>Setup.Apply(path,op,ConfirmLoader));
      await Task.Run(()=>Setup.SyncPlugin(home,op==2));
      if(manager!=null){
        string done=op==0?"联机 MOD 安装完成":"联机 MOD 更新完成";
        string notice=Setup.ManagerNotice(manager);
        try{OpenManager(manager);}
        catch(Exception ex){
          notice+="\r\n\r\n自动打开 DMM 或导入目录失败，请按上面的路径手动打开。\r\n"+ex.Message;
        }
        message="DMM 管理器位置  "+manager;
        MessageBox.Show(this,notice,done,MessageBoxButtons.OK,MessageBoxIcon.Information);
      }
    }
    catch(Exception e){message=e.Message;MessageBox.Show(this,message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    busy=false;paths.Enabled=browse.Enabled=true;RefreshState();state.Text=message;
 }
}
