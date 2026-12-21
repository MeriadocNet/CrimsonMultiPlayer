using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CrimsonCoop.PanelApp;

// A child of the 4090 ASI, started only by a normal Steam launch. It never
// creates a game process. The original user's save identity stays in this child.
internal static class SteamBoot
{
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,int flags,StringBuilder path,ref int size);

    internal static string Explain(string code) => code switch
    {
        "password" => "输入的密码不正确，若首次加入游戏，则该用户名已经被使用，请更换其他用户名",
        "banned" => "该用户已被服务器封禁。",
        "S01" => "S01 未找到账号目录。请先进入单人游戏保存一次并正常退出。",
        "S02" => "S02 无法匹配当前 Steam 账号。请确认已登录并用该账号启动过单人游戏。请勿删除其他账号目录。",
        "S03" => "S03 存档账号目录结构异常，已停止切换。",
        "S04D" => "S04D 本机账号存档目录有非槽位文件夹。请先备份，检查是否有解压或备份目录。",
        "S04F" => "S04F 本机账号存档目录有额外文件。请先备份并检查，不要删除存档。",
        "S04N" => "S04N 本机槽位编号重复（如 slot1 和 slot01）。请先备份并核对。",
        "S04" => "S04 联机存档或备份槽位异常。请保留原档并联系管理员。",
        "S05" => "S05 存档槽缺少双文件、文件为空或有额外文件。",
        "S06" => "S06 检测到链接或不支持的文件类型。",
        "S07" => "S07 上次单人档恢复未确认。请先退出并保留备份。",
        "S08" => "S08 游戏已开始读取存档。请检查 ASI 加载顺序。",
        "S09" => "S09 请确认只运行一个游戏实例。",
        "S10" => "S10 无法确认 Steam 游戏进程和安装路径。",
        "S11" => "S11 当前 Windows 本地用户目录无法确认。",
        "S12" => "S12 单人存档槽超过 128 个，已停止切换。",
        "S13" => "S13 存档正在变化。请确认云同步已关闭。",
        "S14" => "S14 无法访问游戏进程，请核对运行权限。",
        "S15" => "S15 无法创建联机目录或确认系统路径。",
        "S16" => "S16 联机存档目录或路径校验失败。",
        "S17" => "S17 文件访问被拒绝，请检查目录权限或文件占用。",
        "S18" => "S18 本地磁盘空间不足。",
        "damaged" => "S19 角色存档校验失败，请保留本机备份。",
        "kit" => "M01 联机组件不完整，请使用安装器更新。",
        "layout" => "M02 联机运行库路径异常，请核对安装位置。",
        "version" => "N01 服务器协议不兼容，请核对版本。",
        "input" => "M03 请核对昵称和服务器地址。",
        "pending" => "有待回传的联机进度，请用原用户名补传。若服务器已换档，可选择「清空当前待同步进度」。",
        "old" => "原目录有未完成进度，请点击补传并选择原联机目录。若服务器已换档，可选择「清空当前待同步进度」。",
        "archive" => "待同步进度备份或校验失败，请检查本机磁盘空间和目录权限。",
        "missing" => "没有找到待回传的进度。",
        "offline" => "服务器世界尚未就绪，请稍后重试。",
        "full" => "服务器已满，请等待空位。",
        "dns" => "域名解析失败，请核对服务器地址。",
        "pin" => "服务器证书不匹配，请与管理员核实。",
        "starter" => "初始存档缺失或校验失败，请核对服务器和 MOD 版本。",
        "account" => "当前 Steam 存档目录与联机角色不匹配，已保留原档。",
        "late" => "已超过安全切换时间。请退出游戏后重新从 Steam 启动。",
        "waitRestore" => "切换未完成，请退出本次游戏，待单人档恢复后再启动。",
        "busy" => "角色正在使用中，请稍后重试。",
        "conflict" => "服务器已有新进度。本机进度已保留。",
        "io" => "连接或存档读写失败，请检查网络和磁盘。",
        "auth" or "disabled" => "服务器拒绝连接，请检查开放加入设置。",
        _ when System.Text.RegularExpressions.Regex.IsMatch(code,@"^E[MSBPFNGI][0-9]{1,5}$") =>
            code+" 联机检查未通过，请反馈此编号。",
        _ => "M04 联机检查未通过，请反馈此编号。"
    };

    private static void Warn(string msg) =>
        MessageBox.Show(msg,"红色沙漠 · 多人联机",MessageBoxButtons.OK,MessageBoxIcon.Warning);

    private static async Task<JsonElement> ReadAsync(Process worker)
    {
        var line=await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(45));
        if (line is null || line.Length>2048) throw new InvalidDataException();
        return JsonSerializer.Deserialize<JsonElement>(line);
    }

    internal static byte[] Encode(JsonElement result,string address,string nickname)
    {
        string Get(string key) => result.GetProperty(key).GetString() ?? "";
        var numeric=Get("endpoint");
        if (!Bridge.ValidName(nickname) || !Bridge.ValidEndpoint(address) ||
            !Wire.Endpoint(numeric,out var ep) || ep!.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork ||
            !address.EndsWith(":"+ep.Port,StringComparison.Ordinal) ||
            (Wire.Endpoint(address,out var ip) && !ep.Equals(ip)) ||
            Get("mode") is not ("new" or "continue") ||
            new[]{"pin","run","room"}.Any(k=>Get(k).Length!=(k=="pin"?64:16) || !Get(k).All(char.IsAsciiHexDigit)))
            throw new InvalidDataException();
        // Exactly nine fields, no command strings, save data, or server-issued room code.
        bool staged=result.TryGetProperty("steamSlots",out var swap) && swap.GetBoolean();
        string[] parts=[staged?"CD2":"CD1",address,nickname,numeric,Get("pin"),Get("mode"),
                        result.GetProperty("mesh").GetBoolean()?"3":"0",Get("run"),Get("room")];
        return Encoding.Unicode.GetBytes(string.Join('\n',parts));
    }

    // Only direct loader inputs and active DMM mappings. Never walk a mod library.
    internal static string[] ModWarnings(string bin)
    {
        var warnings=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        bool dmm=false;
        foreach(string folder in new[]{"","scripts","plugins","asi"})
        {
            string directory=Path.Combine(bin,folder);
            try
            {
                if(!Directory.Exists(directory) ||
                   (File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0) continue;
                foreach(string file in Directory.EnumerateFiles(directory,"*",SearchOption.TopDirectoryOnly))
                {
                    string ext=Path.GetExtension(file).ToLowerInvariant();
                    if(ext is not (".asi" or ".addon64") && !(folder=="plugins" && ext==".dll")) continue;
                    switch(Path.GetFileName(file).ToLowerInvariant())
                    {
                        case "crimsoncoop.asi": case "charactercreator.asi": continue;
                        case "dmmruntime.asi": dmm=true; continue;
                    }
                    warnings.Add(Path.Combine("bin64",folder,Path.GetFileName(file)));
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { warnings.Add("无法读取 "+Path.Combine("bin64",folder)); }
        }
        if(dmm)
        {
            try
            {
                var path=Path.Combine(bin,"dmm","manifest.tsv");
                if(File.Exists(path) && (File.GetAttributes(Path.GetDirectoryName(path)!)&FileAttributes.ReparsePoint)==0 &&
                   (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)
                {
                    foreach(string line in File.ReadLines(path))
                    {
                        if(line.Split('\t') is not ["file",var key,var source]) continue;
                        if(Path.GetExtension(key).ToLowerInvariant() is not
                            (".asi" or ".addon64" or ".dll" or ".paz" or ".papgt" or ".paac" or ".dds" or
                             ".pabc" or ".pac" or ".pac_xml" or ".pappt" or ".prefab" or ".xml")) continue;
                        // Inspect only the manifest text. Never open paths supplied by a mod.
                        var parts=source.Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries);
                        int index=Array.FindLastIndex(parts,p=>p.Equals("mods",StringComparison.OrdinalIgnoreCase));
                        if(index<0 || index+2>=parts.Length) continue;
                        var mod=parts[index+1];
                        if(mod.ToLowerInvariant() is "crimsonmultiplayer" or "character creator enhanced - barber"
                            or "character creator enhanced" or "charactercreator") continue;
                        warnings.Add("DMM · mods\\"+mod);
                    }
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { warnings.Add(@"无法读取 bin64\dmm\manifest.tsv"); }
        }
        return warnings.ToArray();
    }

    internal static Form ConflictPage(string[] warnings)
    {
        var dialog=new Form { FormBorderStyle=FormBorderStyle.FixedDialog, MaximizeBox=false, MinimizeBox=false };
        Style.Theme(dialog,"联机 MOD 兼容性检查",new Size(560,340));
        dialog.StartPosition=FormStartPosition.CenterParent;
        dialog.Padding=new Padding(20,12,20,18);
        var cancel=Style.ActionButton("取消加入");
        var proceed=Style.ActionButton("已确认无冲突，继续游戏",true);
        cancel.DialogResult=DialogResult.Cancel;
        proceed.DialogResult=DialogResult.OK;
        dialog.AcceptButton=dialog.CancelButton=cancel;
        var list=new TextBox { Multiline=true,ReadOnly=true,WordWrap=false,ScrollBars=ScrollBars.Both,
            Dock=DockStyle.Fill,TabStop=false,BackColor=Style.Ground,ForeColor=Style.Ink,Lines=warnings };
        dialog.Controls.Add(Style.Rows(
            (44,Style.TextLabel("以下项目可能与联机冲突",Style.Gold,13,true)),
            (0,list),
            (64,Style.TextLabel("建议先禁用不兼容的模组。继续可能导致不同步或游戏崩溃。确认仅对本次加入有效。")),
            (50,Style.Cols((160,cancel),(12,new Panel()),(0,proceed)))));
        return dialog;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
    internal static async Task ServeGrant(uint pid,string grant,CancellationToken token)
    {
        try
        {
            using var p=new NamedPipeServerStream("CrimsonGrant-"+pid,PipeDirection.Out,1,
                PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
            await p.WaitForConnectionAsync(token).ConfigureAwait(false);
            if(!GetNamedPipeClientProcessId(p.SafePipeHandle,out var client)) return;
            using var proc=Process.GetProcessById((int)client);
            if(!string.Equals(proc.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return;
            await p.WriteAsync(Encoding.ASCII.GetBytes(grant),token).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException) { }
    }
    internal static void Run(string id)
    {
        if (!Guid.TryParseExact(id,"N",out _)) return;
        Process? profile=null;
        byte[]? selection=null;
        uint gamePid=0;
        bool switching=false;
        SteamModeForm? login=null;
        string? grant=null;
        long deadline=DateTimeOffset.UtcNow.AddSeconds(110).ToUnixTimeMilliseconds();
        Task<string?> Prepare(string address,string name,ProfileAction action) => ProcessProfile(address,name,action,null);
        async Task<string?> ProcessProfile(string address,string name,ProfileAction action,string? old)
        {
            Process? job=null;
            try
            {
                if(action==ProfileAction.Join && !login!.ConfirmedMods)
                {
                    var warnings=await Task.Run(()=>ModWarnings(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."))));
                    if(warnings.Length!=0)
                    {
                        using var dialog=ConflictPage(warnings);
                        if(dialog.ShowDialog(login!)!=DialogResult.OK)
                            return "已取消加入。请核对模组后重试。";
                        if(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=deadline)
                            return "本次启动已超时，请重新启动游戏。";
                    }
                }
                var dir=await Task.Run(ModRuntime.Ensure);
                var start=new ProcessStartInfo(Path.Combine(dir,"python.exe")) {
                    WorkingDirectory=dir,UseShellExecute=false,RedirectStandardOutput=true,
                    RedirectStandardInput=true,CreateNoWindow=true,StandardInputEncoding=new UTF8Encoding(false),
                    StandardOutputEncoding=Encoding.UTF8
                };
                foreach (var arg in new[]{"-I","-B","-X","utf8",Path.Combine(dir,"mod_profile.py")})
                    start.ArgumentList.Add(arg);
                if(action==ProfileAction.Discard && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=deadline)
                    return Explain("late");
                job=Process.Start(start) ?? throw new IOException();
                if(action==ProfileAction.Discard)
                {
                    // This is a local operation. Never send credentials, join or hand off Steam slots.
                    await job.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{
                        op="discard", server=address, name, confirmed=true
                    }));
                    var response=await ReadAsync(job);
                    return response.GetProperty("status").GetString() switch {
                        "discarded"=>null,
                        "error"=>Explain(response.GetProperty("error").GetString() ?? ""),
                        _=>Explain("io")
                    };
                }
                bool retry=action==ProfileAction.Retry;
                await job.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{
                    op=retry?"retry":"join",server=address,name,cloudOff=!retry,old,
                    steamSlots=!retry,adventure296=!retry,gamePid,deadline,password=login!.Password
                }));
                var result=await ReadAsync(job);
                if(result.GetProperty("status").GetString()=="registered")
                {
                    string notice;
                    try
                    {
                        Clipboard.SetText($"用户名 {name}\r\n密码 {login!.Password}");
                        notice="检测到新用户，正在以用户名和密码注册，用户名和密码已复制到剪贴板";
                    }
                    catch(ExternalException) { notice="已注册，剪贴板被占用，未复制账号密码。请自行保存。"; }
                    login!.Notice(notice);
                    await Task.Delay(1500);
               	    result=await ReadAsync(job);
                }
                if(!retry && result.GetProperty("status").GetString()=="adventure296"){
                    var runId=result.GetProperty("run").GetString()??"";
                    login!.Notice("正在核对联机档。首次迁移会备份并完成 296 项冒险任务，包含 DLC。");
                    int changed;
                    try{changed=await Task.Run(()=>StoryMigration.Run(runId));}
                    catch(Exception){
                        await job.StandardInput.WriteLineAsync("cancel");
                        await ReadAsync(job);
                        return "任务迁移校验失败，已取消加入。个人存档和服务端角色未修改。";
                    }
                    if(changed>0)login!.Notice($"已备份并迁移 {changed} 个联机槽。正常退出后同步。");
                    await job.StandardInput.WriteLineAsync("verified");
                    result=await ReadAsync(job);
                }
                var status=result.GetProperty("status").GetString();
                if (status=="error")
                {
                    string code=result.GetProperty("error").GetString() ?? "";
                    if (code!="old" || !retry || old!=null) return Explain(code);
                    await job.WaitForExitAsync();
                    using var picker=new FolderBrowserDialog {
                        Description="选择原联机目录（包含 ServerData 文件夹），只补传本角色的独立存档。",
                        UseDescriptionForTitle=true,ShowNewFolderButton=false
                    };
                    if (picker.ShowDialog()!=DialogResult.OK) return "已取消补传，原进度已保留。";
                    return await ProcessProfile(address,name,ProfileAction.Retry,picker.SelectedPath);
                }
                if (retry) return status switch {
                    "saved"=>null, "empty"=>"上次未产生完整存档。可以重新选择多人联机。", _=>Explain("io")
                };
                if (status!="ready") return Explain("profile");
                grant=result.GetProperty("ticket").GetString();
                if(!Wire.Hex(grant)) return Explain("auth");
                selection=Encode(result,address,name);
                switching=result.TryGetProperty("steamSlots",out var mode) && mode.GetBoolean();
                profile=job;
                job=null;
                return null;
            }
            catch (Exception) when (action!=ProfileAction.Discard) { return Explain("io"); }
            finally { if (job!=null) { job.StandardInput.Close(); job.Dispose(); } }
        }

        try
        {
            using var pipe=new NamedPipeClientStream(".","CrimsonMode-"+id,PipeDirection.InOut,
                PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous,
                System.Security.Principal.TokenImpersonationLevel.Identification);
            pipe.Connect(10000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)) return;
            gamePid=pid;
            using var game=Process.GetProcessById(checked((int)pid));
            var path=new StringBuilder(1024);
            int size=path.Capacity;
            var expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","CrimsonDesert.exe"));
            if (!QueryFullProcessImageNameW(game.SafeHandle,0,path,ref size) ||
                !expected.Equals(path.ToString(),StringComparison.OrdinalIgnoreCase)) return;
            using (var form=login=new SteamModeForm(Prepare))
            {
                using var timer=new System.Windows.Forms.Timer{Interval=500};
                timer.Tick+=(_,_)=>{ if (game.HasExited) form.Close(); };
                timer.Start();
                if (form.ShowDialog()!=DialogResult.OK || profile==null || selection==null)
                {
                    pipe.Write(BitConverter.GetBytes(0));
                    return;
                }
            }
            using var expire=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            _=ServeGrant(gamePid,grant!,expire.Token);
            pipe.Write(BitConverter.GetBytes(selection.Length));
            pipe.Write(selection);
            var ack=new byte[1];
            using (var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                pipe.ReadExactlyAsync(ack.AsMemory(),timeout.Token).AsTask().GetAwaiter().GetResult();
            pipe.WriteByte(1);
            pipe.Close();
            if (switching ? ack[0]!=3 : ack[0] is not (1 or 2))
            {
                profile.StandardInput.WriteLine("unused");
                if (!switching) profile.WaitForExit(5000);
                Warn(switching ? "未能确认联机槽位，请退出本次游戏，等待单人档自动恢复。"
                               : "未能在读档前确认隔离目录。已取消联机，请勿在本次启动中创建联机存档。");
                return;
            }
            game.WaitForExit();
            if (ack[0]==2)
            {
                // The offline test supervisor first restores the six personal
                // slots and transfers only fresh game-written pairs to this run.
                var root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var receipt=Path.Combine(root,"CrimsonCoop","Mod","BlankTrial",$"restored-{pid}.flag");
                long waitUntil=Environment.TickCount64+45000;
                while (!File.Exists(receipt) && Environment.TickCount64<waitUntil) Thread.Sleep(250);
                if (!File.Exists(receipt))
                {
                    profile.StandardInput.WriteLine("crash");
                    Warn("尚未收到原存档恢复回执。请先核对备份，暂勿重新启动游戏。");
                    return;
                }
            }
            profile.StandardInput.WriteLine(game.ExitCode==0?"exit":"crash");
            var done=Task.Run(()=>ReadAsync(profile)).GetAwaiter().GetResult();
            if (done.GetProperty("status").GetString()=="error")
                Warn(Explain(done.GetProperty("error").GetString() ?? ""));
        }
        catch (Exception)
        {
            if (profile!=null) Warn("未确认联机存档处理结果。请在下次启动时检查待回传进度。");
        }
        finally
        {
            if (profile!=null)
            {
                try { profile.StandardInput.Close(); } catch (IOException) { }
                profile.Dispose();
            }
        }
    }
}
