using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
class Build {
    static int Main(string[] args){
        if(args.Length!=3||String.IsNullOrEmpty(args[0])||String.IsNullOrEmpty(args[1])){Console.Error.WriteLine("Build.cmd stageDir destination.exe");return 1;}
        string stage=Path.GetFullPath(args[0]).TrimEnd('\\'),dest=Path.GetFullPath(args[1]);
        string work=dest+"."+Guid.NewGuid().ToString("N");
        try {
            if(File.Exists(dest)||dest.StartsWith(stage+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("Use a new path outside staging directory");
            if(!File.Exists(Path.Combine(stage,"NewPhoto.exe"))||!Directory.Exists(Path.Combine(stage,"engine")))throw new IOException("Missing NewPhoto.exe or engine/");
            long size=0;foreach(string file in Directory.EnumerateFiles(stage,"*",SearchOption.AllDirectories))size+=new FileInfo(file).Length;
            if(size>1073741824L)throw new IOException("Staging directory exceeds 1 GiB");
            Directory.CreateDirectory(work);
            string zip=Path.Combine(work,"payload.zip"),setup=Path.Combine(work,"Setup.exe");
            ZipFile.CreateFromDirectory(stage,zip,CompressionLevel.Fastest,false);
            using(var input=File.OpenRead(zip))using(var sha=SHA256.Create()){
                string hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
                File.WriteAllText(Path.Combine(work,"Payload.cs"),"static class Payload {public const string Hash=\""+hash+"\";public const long Size="+input.Length+"L;}");
                string source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Setup.cs");
                var info=new ProcessStartInfo(args[2],"/nologo /platform:x64 /target:winexe /codepage:65001 /optimize+ /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll /out:Setup.exe Payload.cs \""+source+"\""){UseShellExecute=false,WorkingDirectory=work};
                using(var ps=Process.Start(info)){ps.WaitForExit();if(ps.ExitCode!=0)return ps.ExitCode;}
                input.Position=0;using(var output=File.Open(setup,FileMode.Append))input.CopyTo(output,1048576);
            }
            File.Move(setup,dest);Console.WriteLine(dest);return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{if(Directory.Exists(work))Directory.Delete(work,true);}
    }
}
