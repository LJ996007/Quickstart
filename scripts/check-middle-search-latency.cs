#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property PublishTrimmed=false
#:property SelfContained=true
#:property RuntimeIdentifier=win-x64
#:project ../Quickstart/Quickstart.csproj

using System.Diagnostics;
using System.Reflection;
using Quickstart.Core;
using Quickstart.UI;

// dotnet run --file scripts/check-middle-search-latency.cs -p:NuGetAudit=false
static class SearchLatency
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static T Field<T>(object form, string name) => (T)form.GetType().GetField(name, Flags)!.GetValue(form)!;
    static object? Call(object form, string name, params object?[] args) =>
        form.GetType().GetMethod(name, Flags)!.Invoke(form, args);

    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        AppPaths.SetRootForTests(Path.GetFullPath("artifacts/debug/checks/middle-search-latency/config"));
        using var config = new ConfigManager();
        var launcher = new ProcessLauncher(config);
        using var source = new Form { Text = "Quickstart latency fixture" };
        FileSearchPopup? form = null;
        source.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(250);
                for (var i = 0; i < 6; i++)
                {
                    var timer = Stopwatch.StartNew();
                    var opened = new TaskCompletionSource();
                    source.BeginInvoke(() =>
                    {
                        try
                        {
                            form ??= new FileSearchPopup(config, launcher, compact: true);
                            Call(form, "ShowMiddleSearch", new Point(540, 300), source.Handle);
                            if (!Field<TextBox>(form, "_query").Focused) throw new Exception("Input did not receive focus");
                            opened.SetResult();
                        }
                        catch (Exception ex) { opened.SetException(ex); }
                    });
                    await opened.Task;
                    var focus = timer.Elapsed.TotalMilliseconds;
                    var query = Field<TextBox>(form!, "_query");
                    var list = Field<ListView>(form!, "_results");
                    var painted = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnPaint(object? sender, DrawListViewSubItemEventArgs e)
                    {
                        if (e.ColumnIndex == 0) painted.TrySetResult(timer.Elapsed.TotalMilliseconds);
                    }
                    list.DrawSubItem += OnPaint;
                    timer.Restart();
                    query.Text = "微信";
                    var first = await painted.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    list.DrawSubItem -= OnPaint;
                    while (Field<FileSearchPage?>(form!, "_page") == null && timer.Elapsed.TotalSeconds < 12) await Task.Delay(5);
                    var page = Field<FileSearchPage?>(form!, "_page") ?? throw new Exception("Missing indexed page");
                    var full = timer.Elapsed.TotalMilliseconds;
                    timer.Restart();
                    Call(form!, "ShowPage", page, null);
                    list.Refresh();
                    var render = timer.Elapsed.TotalMilliseconds;
                    timer.Restart();
                    await Field<EverythingSearchClient>(form!, "_client").SearchAsync(config.Config.EverythingPath, "微信", 0, 1, CancellationToken.None);
                    Console.WriteLine($"sample={i+1} focus={focus:F1} firstPaint={first:F1} fullPage={full:F1} ipc={timer.Elapsed.TotalMilliseconds:F1} bindPaint={render:F1} ms, rows={list.Items.Count}");
                    form!.Hide();
                    source.Activate();
                    await Task.Delay(150);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { form?.Dispose(); source.Close(); }
        };
        Application.Run(source);
    }
}
