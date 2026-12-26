// Run on a Windows desktop. --baseline records the previous build without enforcing the new rendering guarantees.
#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property SelfContained=true
#:property RuntimeIdentifier=win-x64
#:project ../Quickstart/Quickstart.csproj
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Quickstart.Core;
using Quickstart.UI;

class ReturnChecks
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static T Field<T>(object obj,string key) => (T)obj.GetType().GetField(key,F)!.GetValue(obj)!;
    static object? Call(object obj,string key,params object?[] args) => obj.GetType().GetMethod(key,F)!.Invoke(obj,args);
    static void Check(bool ok,string message) { if(!ok) throw new Exception(message); }
    static async Task Until(Func<bool> test,string label)
    {
        var start=Stopwatch.StartNew();
        while (!test()) { if (start.Elapsed.TotalSeconds>12) throw new Exception(label); await Task.Delay(20); }
    }
    [DllImport("user32", EntryPoint="SendMessageW", CharSet=CharSet.Unicode)] static extern nint GetCue(nint h,int msg,StringBuilder text,nint length);
    [DllImport("user32")] static extern nint GetDC(nint h);
    [DllImport("user32")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32")] static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint rop);
    [DllImport("user32", EntryPoint="SendMessageW")] static extern nint ChangeDpi(nint hwnd, int message, nint dpi, ref WinRect rect);
    [StructLayout(LayoutKind.Sequential)] struct WinRect { public int Left, Top, Right, Bottom; }

    sealed class ListTrace : NativeWindow, IDisposable
    {
        public int Clears;
        private readonly ListView _list;
        private readonly Stopwatch _return = new();
        public int MinimumPaintRows { get; private set; }
        public long? FirstPaintMs { get; private set; }
        public ListTrace(ListView list)
        {
            _list = list;
            AssignHandle(list.Handle);
        }
        public void StartReturn()
        {
            MinimumPaintRows = int.MaxValue;
            FirstPaintMs = null;
            _return.Restart();
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg==0x1009) Clears++; // LVM_DELETEALLITEMS
            base.WndProc(ref m);
            if (m.Msg == 0x000f && _return.IsRunning && _list.Visible)
            {
                MinimumPaintRows = Math.Min(MinimumPaintRows, _list.Items.Count);
                FirstPaintMs ??= _return.ElapsedMilliseconds;
            }
        }
        public void Dispose() => ReleaseHandle();
    }

    sealed class PaintTrace(TextBox box) : NativeWindow, IDisposable
    {
        public Rectangle? First;
        public string? CapturePath;
        public void Attach(object? sender, EventArgs args) => AssignHandle(box.Handle);
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x000f && box.Visible) First ??= box.RectangleToScreen(box.ClientRectangle);
            base.WndProc(ref m);
            if (m.Msg == 0x000f && box.Visible && CapturePath is { } path)
            {
                CapturePath = null;
                using var image = new Bitmap(box.ClientSize.Width, box.ClientSize.Height);
                using var graphics = Graphics.FromImage(image);
                var target = graphics.GetHdc();
                var source = GetDC(box.Handle);
                try { Check(BitBlt(target, 0, 0, image.Width, image.Height, source, 0, 0, 0x00CC0020), "Cannot capture EDIT paint"); }
                finally { ReleaseDC(box.Handle, source); graphics.ReleaseHdc(target); }
                image.Save(path);
            }
        }
        public void Dispose() { if (Handle != 0) ReleaseHandle(); }
    }

    static async Task Run(Form source, ConfigManager config, string root, string mode, bool baseline, int cold)
    {
        var search = mode != "right";
        var label=mode+"-"+cold;
        var folder=Directory.CreateDirectory(Path.Combine(root,label)).FullName;
        var changed=Path.Combine(folder,"匹配-new.md");
        if(File.Exists(changed)) File.Delete(changed);
        for(int i=0;i<72;i++) File.WriteAllText(Path.Combine(folder,$"匹配-{i:D2}.md"),"# 预览 "+i);
        File.WriteAllText(Path.Combine(folder,"不同.md"),"# 其他");
        using var host=search?(Form)new FileSearchPopup(config,new ProcessLauncher(config),mode=="middle"):
            (Form)Activator.CreateInstance(typeof(FileSearchPopup).Assembly.GetType("Quickstart.UI.RadialFolderBrowserPopup")!,config)!;
        var query=Field<TextBox>(host,"_query");
        var list=Field<ListView>(host,"_results");
        using var paint = new PaintTrace(query);
        if (query.IsHandleCreated) paint.Attach(null, EventArgs.Empty);
        query.HandleCreated += paint.Attach;
        var anchor=new Point(450,220);
        for(int pass=0;pass<2;pass++)
        {
            paint.First = null;
            paint.CapturePath = Path.Combine(root,$"{label}-paint-open{pass}.png");
            if(mode=="middle") Call(host,"ShowMiddleSearch",anchor,source.Handle);
            else if(mode=="left")
            {
                ((FileSearchPopup)host).ShowSearch(detectDialog:false);
                host.Size = host.MinimumSize;
            }
            else Call(host,"ShowFolder",folder,"目录",new Rectangle(anchor,new Size(100,40)));
            query.Update();
            Console.WriteLine($"{label} open{pass} firstPaint={paint.First} settled={query.RectangleToScreen(query.ClientRectangle)}");
            using var shot=new Bitmap(host.Width,host.Height);
            host.DrawToBitmap(shot,host.ClientRectangle);
            shot.Save(Path.Combine(root,$"{label}-open{pass}.png"));
            if(pass==0) host.Hide();
        }
        query.HandleCreated -= paint.Attach;
        if(search) await (Task)Call(host,"BrowseFolderAsync",folder)!;
        await Until(()=>list.Items.Count==73,"Folder did not load");
        list.Focus();
        paint.CapturePath = Path.Combine(root,label+"-paint-folder.png");
        query.Refresh();
        var cue=new StringBuilder(120);
        GetCue(query.Handle,0x1502,cue,120);
        using(var shot=new Bitmap(query.Width,query.Height))
        {
            query.DrawToBitmap(shot,query.ClientRectangle);
            shot.Save(Path.Combine(root,label+"-cue.png"));
            using var painted = new Bitmap(Path.Combine(root,label+"-paint-folder.png"));
            var different = 0;
            for (var y = 0; y < painted.Height; y++)
                for (var x = 0; x < painted.Width; x++)
                    if (((painted.GetPixel(x,y).ToArgb() ^ shot.GetPixel(x,y).ToArgb()) & 0xffffff) != 0) different++;
            Console.WriteLine($"{label} EDIT paint vs print: {different} different pixels");
            if (!baseline) Check(different == 0, "Live placeholder differs from the native single-render cue");
        }
        Console.WriteLine($"{label} dpi={host.DeviceDpi} managed cue=[{query.PlaceholderText}] native cue=[{cue}] input bounds={query.Bounds}");
        if(!baseline) Check(query.PlaceholderText.Length==0 && cue.ToString()=="筛选当前文件夹","Expected one native placeholder renderer");
        query.Text="匹配";
        await Until(()=>list.Items.Count==72,"Filter did not complete");
        using var trace=new ListTrace(list);
        for(int pass=0;pass<(baseline ? 3 : 4);pass++)
        {
            var row=list.Items[35];
            row.Selected=row.Focused=true;
            list.TopItem=list.Items[30];
            var top=list.TopItem!.Text;
            var selected=row.Text;
            var widths=list.Columns.Cast<ColumnHeader>().Select(c=>c.Width).ToArray();
            var cell=row.SubItems[0].Bounds;
            var click=new MouseEventArgs(MouseButtons.Left,1,cell.Left+8,cell.Top+cell.Height/2,0);
            if(search) Call(list,"OnMouseClick",click); else Call(host,"OnResultClick",list,click);
            if(!baseline)
            {
                var pane=Field<OfficePreviewPane>(host,"_preview");
                Check(host.Visible && list.Visible && pane.Visible && pane.FindForm()==host,"Click did not expand the embedded split-pane preview");
                widths=list.Columns.Cast<ColumnHeader>().Select(c=>c.Width).ToArray();
                list.Focus();
                Call(host,"ProcessCmdKey",new Message(),Keys.Space);
            }
            await Until(()=>!host.Visible && Field<Form?>(host,search?"_standalonePreview":"_previewPopup") is {Visible:true},"Preview did not open");
            var popup=Field<Form>(host,search?"_standalonePreview":"_previewPopup");
            if(pass==2) File.WriteAllText(changed,"# 已增加");
            if(pass==3) File.Delete(Path.Combine(folder,selected));
            var clears=trace.Clears;
            var sw=Stopwatch.StartNew();
            trace.StartReturn();
            var visibleRows = -1;
            void Visible(object? sender, EventArgs e) { if (host.Visible) visibleRows = list.Items.Count; }
            host.VisibleChanged += Visible;
            Field<Button>(Field<OfficePreviewPane>(popup,"_pane"),"_back").PerformClick();
            Check(!popup.Visible, "Back reopened the preview instead of returning to the list");
            host.VisibleChanged -= Visible;
            var count=list.Items.Count;
            var elapsed=sw.ElapsedMilliseconds;
            Check(host.Visible,"Back did not show the source");
            await Until(()=>list.Items.Count>=72,"Return did not recover");
            if(!baseline && pass==2) await Until(()=>list.Items.Count==73,"Added file not reflected");
            if(pass==3) await Until(()=>list.Items.Count==72 && !list.Items.Cast<ListViewItem>().Any(i=>i.Text==selected),"Deleted file not reflected");
            await Task.Delay(150);
            var same=list.Items.Contains(row);
            var paintMs = trace.FirstPaintMs?.ToString() ?? "no repaint";
            Console.WriteLine($"{label} return{pass} firstPaint={paintMs} handler={elapsed}ms visibleRows={visibleRows} immediateRows={count} clears={trace.Clears-clears} retained={same} top={top}->{list.TopItem?.Text}");
            if(!baseline)
            {
                Check(visibleRows>=72 && count>=72 && trace.MinimumPaintRows>=72 &&
                    (pass>=2 || (same && trace.Clears==clears)), "Return painted an empty list or rebound unchanged rows");
                Check(query.Text=="匹配" && list.SelectedItems.Count==1 &&
                    (pass==3 ? list.SelectedIndices[0]==35 : list.SelectedItems[0].Text==selected) &&
                    top==list.TopItem?.Text && widths.SequenceEqual(list.Columns.Cast<ColumnHeader>().Select(c=>c.Width)),
                    "Filter, selection, scroll or columns changed on return");
            }
        }
        var nativeDpi = host.DeviceDpi;
        foreach (var dpi in new[] { 96, 144, 192, nativeDpi })
        {
            var bounds = host.Bounds;
            var rect = new WinRect { Left=bounds.Left, Top=bounds.Top, Right=bounds.Left+bounds.Width*dpi/host.DeviceDpi,
                Bottom=bounds.Top+bounds.Height*dpi/host.DeviceDpi };
            ChangeDpi(host.Handle, 0x02E0, dpi | dpi << 16, ref rect);
            await Task.Yield();
            Check(query.Parent!.ClientRectangle.Contains(query.Bounds) && query.Text=="匹配", $"Input clipped at simulated DPI {dpi}");
        }
        host.Hide();
        Console.WriteLine($"PASS {label}");
    }
    [STAThread] static int Main(string[] args)
    {
        var baseline=args.Contains("--baseline");
        var root=Path.GetFullPath("artifacts/debug/checks/first-frame/"+(baseline?"before":"after"));
        Directory.CreateDirectory(root);
        AppPaths.SetRootForTests(Path.Combine(root,"config"));
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var config=new ConfigManager();
        config.Config.FileDialogNavigationEnabled=false;
        using var source=new Form();
        int code=0;
        source.Shown+=async (_,_)=>{
            try { await Task.Delay(120);
                for(int i=0;i<2;i++) foreach(var mode in new[]{"left","middle","right"})
                {
                    var label=mode+"-"+i;
                    if (!args.Any(a=>a.StartsWith("--case=")) || args.Contains("--case="+label))
                        await Run(source,config,root,mode,baseline,i);
                }
            } catch(Exception ex){ Console.Error.WriteLine(ex); code=1; }
            finally { source.Close(); }
        };
        Application.Run(source);
        return code;
    }
}
