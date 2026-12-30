using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class Studio {
    readonly string libraryRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewPhoto", "Library");
    readonly List<string> libraryFiles = new List<string>();
    readonly Timer draftTimer = new Timer { Interval = 3500 };
    readonly object draftGate = new object();
    readonly CheckBox draftOption = new CheckBox { Text = "自动保存本地草稿（扁平图）", Left = 4, Top = 80, Width = 254, Height = 30 };
    Label draftInfo;
    FileStream libraryLease;
    bool draftWriting, libraryReady, draftPending;
    long draftEpoch;
    string draftFile { get { return Path.Combine(libraryRoot, "recovery.dat"); } }
    string recentFile { get { return Path.Combine(libraryRoot, "exports.dat"); } }
    string disabledFile { get { return Path.Combine(libraryRoot, "disabled"); } }

    static byte[] LibraryRead(string file) {
        return ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
    }
    // Photos and paths are encrypted for this Windows account before any file is created.
    static void LibraryWrite(string file, byte[] data, Func<bool> current, object gate) {
        byte[] cipher = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                stream.Write(cipher, 0, cipher.Length);
                stream.Flush(true);
            }
            lock (gate) {
                if (!current()) return;
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    void SetupLibrary(TabPage panel) {
        var recent = Btn(panel, "历史作品", 4, 5, 120, OpenLibrary);
        var restore = Btn(panel, "恢复草稿", 132, 5, 122, RecoverDraft);
        Txt(panel, "仅记录最近 40 个导出路径，不复制作品", 4, 45, 252, 34);
        panel.Controls.Add(draftOption);
        draftInfo = Txt(panel, "草稿不包含撤销记录和图层", 4, 110, 254, 46);
        recent.Enabled = restore.Enabled = draftOption.Enabled = false;
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--test") >= 0) return;
        Shown += (sender, e) => {
            try {
                Directory.CreateDirectory(libraryRoot);
                libraryLease = new FileStream(Path.Combine(libraryRoot,"active.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if (File.Exists(recentFile)) {
                    try { libraryFiles.AddRange(Encoding.UTF8.GetString(LibraryRead(recentFile)).Split(new[]{'\n'}, StringSplitOptions.RemoveEmptyEntries)); }
                    catch (Exception) { draftInfo.Text = "历史读取失败，草稿功能仍可用"; }
                }
                draftOption.Checked = !File.Exists(disabledFile);
                recent.Enabled = restore.Enabled = draftOption.Enabled = true;
                libraryReady = true;
                if (File.Exists(draftFile)) {
                    draftPending = true;
                    var choice = MessageBox.Show(this, "发现上次未正常关闭的扁平图草稿。\n是：恢复草稿；否：删除草稿；取消：保留并暂停自动保存。", "NewPhoto · 异常恢复", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (choice == DialogResult.Yes) Safe(RecoverDraft);
                    else if (choice == DialogResult.No) ClearDraft();
                    if (draftPending) draftInfo.Text = "旧草稿已保留；恢复前暂停自动保存";
                }
            } catch (Exception) { draftInfo.Text = "其他窗口正在使用作品库，或目录不可写"; }
        };
        draftTimer.Tick += WriteDraft;
        draftOption.CheckedChanged += (s,e) => Safe(() => {
            if (!libraryReady) return;
            if (draftOption.Checked) { File.Delete(disabledFile); draftInfo.Text = "草稿不包含撤销记录和图层"; ScheduleDraft(); }
            else { File.WriteAllText(disabledFile, "off"); if (!draftPending) ClearDraft(); draftInfo.Text = "自动保存已关闭"; }
        });
        FormClosed += (s,e) => {
            if (libraryReady && !draftPending) ClearDraft();
            libraryReady = false;
            draftTimer.Dispose();
            if (libraryLease != null) libraryLease.Dispose();
        };
    }

    void ScheduleDraft() {
        if (!libraryReady || draftPending || !draftOption.Checked) return;
        if (!dirty) { ClearDraft(); return; }
        // Keep a bounded interval even if edits continue without a pause.
        if (!draftTimer.Enabled) draftTimer.Start();
    }
    void ClearDraft() {
        if (!libraryReady) return;
        draftTimer.Stop();
        lock (draftGate) {
            draftEpoch++;
            try {
                File.Delete(draftFile);
                draftPending = false;
                draftInfo.Text = "草稿不包含撤销记录和图层";
            } catch (Exception) { draftInfo.Text = "无法清除本地草稿"; }
        }
    }
    async void WriteDraft(object sender, EventArgs e) {
        if (draftWriting || busy || sliding) return;
        draftTimer.Stop();
        if (!libraryReady || !draftOption.Checked || !dirty || draftPending) return;
        draftWriting = true;
        long version = draftEpoch;
        try {
            var settings = CaptureState();
            var snapshot = (Bitmap)original.Clone();
            await Task.Run(() => {
                using (snapshot)
                using (var image = settings.Draw(snapshot, int.MaxValue))
                using (var buffer = new MemoryStream()) {
                    image.Save(buffer, ImageFormat.Png);
                    LibraryWrite(draftFile, buffer.ToArray(), () => version == draftEpoch, draftGate);
                }
            });
            if (libraryReady && version == draftEpoch) draftInfo.Text = "扁平图草稿已保存  ·  " + DateTime.Now.ToString("HH:mm:ss");
        } catch (Exception) {
            if (libraryReady && version == draftEpoch) draftInfo.Text = "草稿未保存，请手动另存为";
        } finally { draftWriting = false; }
    }
    void RecoverDraft() {
        if (!File.Exists(draftFile)) { draftInfo.Text = "暂无可用草稿"; return; }
        if (!CanChange()) return;
        // Block transient Record() calls during SetPic from deleting the only recovery copy.
        draftPending = true;
        using (var stream = new MemoryStream(LibraryRead(draftFile)))
        using (var bitmap = new Bitmap(stream)) SetPic(new Bitmap(bitmap), "已恢复 · 扁平图草稿");
        draftPending = false;
        saved = null; dirty = true; ShowSize(); ScheduleDraft();
    }
    void SaveLibrary() {
        if (libraryFiles.Count == 0) File.Delete(recentFile);
        else LibraryWrite(recentFile, Encoding.UTF8.GetBytes(string.Join("\n",libraryFiles)), () => true, draftGate);
    }
    void RememberExport(string path) {
        if (!libraryReady) return;
        if (!draftPending) ClearDraft();
        libraryFiles.RemoveAll(f => string.Equals(path, f, StringComparison.OrdinalIgnoreCase));
        libraryFiles.Insert(0, path);
        if (libraryFiles.Count > 40) libraryFiles.RemoveRange(40, libraryFiles.Count-40);
        try { SaveLibrary(); } catch (Exception) { draftInfo.Text = "作品已导出，历史记录写入失败"; }
    }
    void OpenLibrary() {
        string selected = null;
        using (var form = new Form { Text="历史作品 · 仅移除记录，不删除照片", Font=Font, BackColor=side, ForeColor=Color.White, ClientSize=new Size(600,370), StartPosition=FormStartPosition.CenterParent, FormBorderStyle=FormBorderStyle.FixedDialog, MaximizeBox=false, MinimizeBox=false }) {
            var files = new ListBox { Left=14, Top=14, Width=572, Height=294, BackColor=dark, ForeColor=Color.White, HorizontalScrollbar=true };
            form.Controls.Add(files);
            Action reload = () => {
                files.Items.Clear();
                foreach (string path in libraryFiles) files.Items.Add(Path.GetFileName(path)+"   ·   "+path);
                if (files.Items.Count > 0) files.SelectedIndex=0;
                else form.Text = "暂无历史作品 · 另存为后显示";
            };
            Action open = () => {
                if (files.SelectedIndex < 0) return;
                string path=libraryFiles[files.SelectedIndex];
                if (!File.Exists(path)) { MessageBox.Show(form,"文件已移动或不可访问，可移除这条记录。"); return; }
                selected=path;form.Close();
            };
            files.DoubleClick += (s,e) => open();
            Btn(form,"打开作品",14,316,168,open,true);
            Btn(form,"移除记录",194,316,168,()=>{if(files.SelectedIndex>=0){libraryFiles.RemoveAt(files.SelectedIndex);SaveLibrary();reload();}});
            Btn(form,"清空历史",376,316,210,()=>{if(MessageBox.Show(form,"仅清空记录，不删除文件。继续？","历史作品",MessageBoxButtons.YesNo)==DialogResult.Yes){libraryFiles.Clear();SaveLibrary();reload();}});
            reload();form.ShowDialog(this);
        }
        if (selected != null) LoadPic(selected);
    }

    void CheckDesktop(){
        ZoomAt(CanvasCenter(),2);if(zoomFactor!=2)throw new Exception("zoom");ResetZoom();
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".dat");
        try{
            using(var ms=new MemoryStream()){
                preview.Save(ms,ImageFormat.Png);LibraryWrite(path,ms.ToArray(),()=>true,draftGate);
                LibraryWrite(path,new byte[]{1},()=>false,draftGate);
                using(var data=new MemoryStream(LibraryRead(path)))using(var img=new Bitmap(data)){
                    if(img.Size!=preview.Size)throw new Exception("draft size");
                }
            }
        }finally{File.Delete(path);}
    }
}
