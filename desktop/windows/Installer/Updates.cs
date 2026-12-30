using System;
using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Collections.Generic;
partial class Studio {
    static readonly Version DesktopBuild = new Version(3,0,0);
    static readonly string UpdatePublicKeyXml = ""; // Pinned at build time. Do not fetch a verification key from a release.
    const string RepoUrl = "https://github.com/ywy151151/NewPhoto/releases/";
    const string ReleaseApi = "https://api.github.com/repos/ywy151151/NewPhoto/releases?per_page=60";
    CancellationTokenSource updateCheck;
    Label updateState;
    void SetupUpdates(TabPage panel){
        var check=Btn(panel,"检查桌面版更新",16,166,256,()=>CheckDesktopUpdates(true));
        updateState=Txt(panel,"离线中 · 不检查更新",16,205,256,43);
        check.Enabled=!offline.Checked;
        bool autoStarted=false;
        offline.CheckedChanged+=(s,e)=>{
            check.Enabled=!offline.Checked;
            if(offline.Checked){if(updateCheck!=null)updateCheck.Cancel();updateState.Text="离线中 · 不检查更新";return;}
            updateState.Text="在线 · 可检查桌面版更新";
            if(Visible&&!autoStarted){autoStarted=true;CheckDesktopUpdates(false);}
        };
        FormClosed+=(s,e)=>{if(updateCheck!=null)updateCheck.Cancel();};
    }
    static Version DesktopTag(string tag){
        Version v;
        if(tag!=null && Regex.IsMatch(tag,@"\Adesktop-v[0-9]+\.[0-9]+\.[0-9]+\z") && Version.TryParse(tag.Substring(9),out v))return v;
        return null;
    }
    static async Task ReceiveUpdate(HttpClient client,string url,Stream target,long limit,CancellationToken token){
        token.ThrowIfCancellationRequested();
        using(var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token)){
            response.EnsureSuccessStatusCode();
            if(response.RequestMessage.RequestUri.Scheme!="https"||response.Content.Headers.ContentLength>limit)throw new InvalidDataException();
            using(var stream=await response.Content.ReadAsStreamAsync()){
                byte[] bytes=new byte[65536];int n;
                while((n=await stream.ReadAsync(bytes,0,bytes.Length,token))>0){
                    if((limit-=n)<0)throw new InvalidDataException();
                    await target.WriteAsync(bytes,0,n,token);
                }
            }
        }
    }
    static async Task<string> UpdateText(HttpClient client,string url,int limit,CancellationToken token){
        using(var stream=new MemoryStream()){
            await ReceiveUpdate(client,url,stream,limit,token);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
    static bool Trusted(string tag,string hash,string sig){
        if(UpdatePublicKeyXml.Length==0||DesktopTag(tag)==null)return false;
        using(var rsa=new RSACryptoServiceProvider(new CspParameters(24))){
            rsa.PersistKeyInCsp=false;rsa.FromXmlString(UpdatePublicKeyXml);
            return rsa.KeySize>=2048 && rsa.VerifyData(Encoding.ASCII.GetBytes(tag+"\n"+hash+"\n"),"SHA256",Convert.FromBase64String(sig));
        }
    }
    async void CheckDesktopUpdates(bool manual){
        if(offline.Checked||updateCheck!=null||IsDisposed)return;
        string file=null;
        using(var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(15)))using(var http=new HttpClient()){
            updateCheck=cancel;var token=cancel.Token;
            try{
                updateState.Text="正在检查 GitHub 桌面版…";
                http.DefaultRequestHeaders.UserAgent.ParseAdd("NewPhoto-Desktop/"+DesktopBuild.ToString());
                var json=await UpdateText(http,ReleaseApi,2000000,token);
                token.ThrowIfCancellationRequested();
                var items=new JavaScriptSerializer().Deserialize<List<Dictionary<string,object>>>(json);
                Version latest=DesktopBuild;string tag=null;
                foreach(var entry in items){
                    if((bool)entry["draft"]||(bool)entry["prerelease"])continue;
                    var name=entry["tag_name"] as string;var v=DesktopTag(name);
                    if(v!=null&&v>latest){latest=v;tag=name;}
                }
                if(tag==null){updateState.Text="未发现更新 · "+DesktopBuild;return;}
                updateState.Text="有新版 "+latest;
                if(offline.Checked)return;
                if(UpdatePublicKeyXml.Length==0){
                    if(MessageBox.Show(this,"发现桌面版 "+latest+"。尚未配置更新验签密钥，不会自动下载安装。打开发布页？","NewPhoto",MessageBoxButtons.YesNo)==DialogResult.Yes&&!offline.Checked)
                        Process.Start(new ProcessStartInfo(RepoUrl+"tag/"+tag){UseShellExecute=true});
                    return;
                }
                if(MessageBox.Show(this,"更新到 "+latest+"？下载、验签成功后再打开安装程序。请先保存当前作品。","NewPhoto",MessageBoxButtons.YesNo)!=DialogResult.Yes||offline.Checked)return;
                updateState.Text="正在获取并验证更新…";
                string asset=RepoUrl+"download/"+tag+"/NewPhoto-Setup.exe";
                string signature=await UpdateText(http,asset+".sig",4096,token);
                token.ThrowIfCancellationRequested();
                file=Path.Combine(Path.GetTempPath(),"NewPhoto-"+Guid.NewGuid().ToString("N")+".exe");
                using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))await ReceiveUpdate(http,asset,output,1153433600L,token);
                using(var input=File.OpenRead(file)){
                    var hash=await Task.Run(()=>{using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");});
                    token.ThrowIfCancellationRequested();
                    if(!Trusted(tag,hash,signature))throw new InvalidDataException("签名无效");
                    if(offline.Checked)return;
                    updateState.Text="更新已验证";
                    if(dirty||busy){updateState.Text="请先保存作品并结束任务后重试";return;}
                    if(MessageBox.Show(this,"验证完成。关闭 NewPhoto 并启动安装程序？","NewPhoto",MessageBoxButtons.YesNo)!=DialogResult.Yes||offline.Checked||dirty||busy)return;
                    Process.Start(new ProcessStartInfo(file){UseShellExecute=false});file=null;Close();
                }
            }catch(Exception){if(!IsDisposed&&!offline.Checked)updateState.Text=manual?"检查或验签失败，未安装":"暂时无法检查更新，可稍后重试";}
            finally{updateCheck=null;if(file!=null){try{File.Delete(file);}catch(IOException){}}}
        }
    }
}
