using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Setup {
    const string Marker = ".newphoto-desktop";
    static string Parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs");
    static string Current {get{return Path.Combine(Parent,"NewPhotoDesktop");}}
    static string Previous {get{return Current+".previous";}}
    static string Exe(string dir){return Path.Combine(dir,"NewPhoto.exe");}
    static bool Managed(string dir){return File.Exists(Path.Combine(dir,Marker)) && File.Exists(Exe(dir)) && (File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0;}
    static void Unpack(string dest){
        Directory.CreateDirectory(dest);
        string archive=dest+".zip";
        using(var buffer=new FileStream(archive,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1048576,FileOptions.DeleteOnClose)){
            using(var self=File.OpenRead(Application.ExecutablePath)){
                self.Seek(-Payload.Size,SeekOrigin.End);
                self.CopyTo(buffer,1048576);
            }
            buffer.Position=0;
            using(var sha=SHA256.Create()){
                if(BitConverter.ToString(sha.ComputeHash(buffer)).Replace("-","")!=Payload.Hash)throw new InvalidDataException("安装包校验失败，请重新获取安装包。");
            }
            buffer.Position=0;
            using(var zip=new ZipArchive(buffer,ZipArchiveMode.Read,true)){
                long remaining=1073741824L;
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var entry in zip.Entries){
                    string name=entry.FullName.Replace('/','\\');
                    string file=Path.GetFullPath(Path.Combine(dest,name));
                    if(name.Contains(":")||Path.IsPathRooted(name)||!file.StartsWith(dest+"\\",StringComparison.OrdinalIgnoreCase)||!names.Add(file)||entry.Length>remaining)throw new InvalidDataException("安装目录结构或大小不符合要求。");
                    remaining-=entry.Length;
                    if(name.EndsWith("\\")){Directory.CreateDirectory(file);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using(var input=entry.Open())using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write)){
                        input.CopyTo(output);if(output.Length!=entry.Length)throw new InvalidDataException(name);
                    }
                }
            }
        }
        if(!File.Exists(Exe(dest))||!Directory.Exists(Path.Combine(dest,"engine")))throw new InvalidDataException("缺少主程序或引擎。");
        File.WriteAllText(Path.Combine(dest,Marker),Payload.Hash);
    }
    static void Link(){
        string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string link=Path.Combine(desktop,"NewPhoto Studio.lnk");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic item=shell.CreateShortcut(link);
        if(File.Exists(link)&&!String.Equals((string)item.TargetPath,Exe(Current),StringComparison.OrdinalIgnoreCase))throw new IOException("已有其他同名快捷方式，请先更名。");
        item.TargetPath=Exe(Current);item.WorkingDirectory=Current;item.Arguments="";item.IconLocation=Exe(Current)+",0";item.Save();
    }
    static void Install(bool rollback,bool test){
        Directory.CreateDirectory(Parent);
        string temp=Current+"."+Guid.NewGuid().ToString("N");
        string backup=temp+".prior";
        if(!Directory.Exists(Current)&&Managed(Previous))Directory.Move(Previous,Current);
        bool hasCurrent=Directory.Exists(Current),hasPrevious=Directory.Exists(Previous);
        if((hasCurrent&&!Managed(Current))||(hasPrevious&&!Managed(Previous)))throw new IOException("安装位置已被其他文件占用。请先检查目录："+Current);
        if(rollback&&!hasPrevious)throw new IOException("尚无可还原的上一版本。");
        try {
            if(!rollback)Unpack(temp);
            if(hasPrevious)Directory.Move(Previous,backup);
            try {
                if(hasCurrent)Directory.Move(Current,Previous);
                try {
                    Directory.Move(rollback?backup:temp,Current);
                    try {if(!test)Link();}
                    catch{Directory.Move(Current,rollback?backup:temp);throw;}
                } catch {if(hasCurrent)Directory.Move(Previous,Current);throw;}
            } catch {if(hasPrevious)Directory.Move(backup,Previous);throw;}
            if(!rollback&&hasPrevious&&Managed(backup))Directory.Delete(backup,true);
        } finally {if(!rollback&&Directory.Exists(temp))Directory.Delete(temp,true);}
    }
    [STAThread] static int Main(string[] args){
        bool test=args.Length==1&&args[0]=="--verify";
        try {
            if(test){
                Parent=Path.Combine(Environment.CurrentDirectory,"verify-"+Guid.NewGuid().ToString("N"));
                try {
                    Install(false,true);File.WriteAllText(Path.Combine(Current,"rollback.test"),"test");
                    Install(false,true);Install(true,true);
                    return File.Exists(Path.Combine(Current,"rollback.test"))?0:2;
                } finally {if(Directory.Exists(Parent))Directory.Delete(Parent,true);}
            }
            Application.EnableVisualStyles();
            bool owner;
            using(var mutex=new Mutex(true,"Local\\NewPhotoDesktopInstall",out owner)){
                if(!owner)throw new IOException("已有安装程序正在运行。");
                if(args.Length==1 && args[0]=="--install-new"){if(Directory.Exists(Current)||Directory.Exists(Previous))return 3;Install(false,false);return 0;}
                bool canRollback=Managed(Previous);
                var answer=MessageBox.Show("请先保存作品并关闭 NewPhoto。\n\n安装到："+Current+"\n创建桌面快捷方式 NewPhoto Studio。\n"+(canRollback?"是：安装或更新；否：还原上一版本；取消：退出。":"是否继续？"),"NewPhoto Studio 安装",canRollback?MessageBoxButtons.YesNoCancel:MessageBoxButtons.OKCancel);
                if(answer==DialogResult.Cancel)return 0;
                Exception failure=null;
                using(var window=new Form{Text="NewPhoto 安装",Width=412,Height=132,StartPosition=FormStartPosition.CenterScreen,ControlBox=false}){
                    window.Controls.Add(new Label{Left=25,Top=12,Width=365,Text="正在校验并部署文件，请勿关闭计算机…"});
                    window.Controls.Add(new ProgressBar{Left=25,Top=48,Width=350,Style=ProgressBarStyle.Marquee});
                    window.Shown+=async (s,e)=>{try{await Task.Run(()=>Install(answer==DialogResult.No,false));}catch(Exception ex){failure=ex;}finally{window.Close();}};
                    window.ShowDialog();
                }
                if(failure!=null)throw failure;
                MessageBox.Show("完成。请从桌面 NewPhoto Studio 启动。","NewPhoto Studio");return 0;
            }
        }catch(Exception ex){if(!test&&args.Length==0)MessageBox.Show(ex.Message,"安装未完成");return 1;}
    }
}
