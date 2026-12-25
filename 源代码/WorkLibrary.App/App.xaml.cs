using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WorkLibrary.Core;

namespace WorkLibrary.App;
public partial class App : Application
{
    private Mutex? singleInstance;
    public static string DataDirectory { get; private set; } = "";
    public static bool Smoke { get; private set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        // Use this app's own taskbar group even when launched by another desktop app.
        SetCurrentProcessExplicitAppUserModelID("WorkLibrary.Desktop");
        base.OnStartup(e);
        Smoke = e.Args.Contains("--smoke");
        string? GetArg(string key) { var i = Array.IndexOf(e.Args, key); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
        DataDirectory = GetArg("--data") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkLibrary", "Data");
        Directory.CreateDirectory(DataDirectory);
        var mutexName="Local\\WorkLibrary."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(DataDirectory).ToUpperInvariant())))[..24];
        singleInstance=new Mutex(true,mutexName,out var firstInstance);
        if(!firstInstance){MessageBox.Show("工作资料管理已在运行，请使用已打开的窗口。","工作资料管理");Shutdown();return;}
        using(var sdk=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkLibrary.Everything64.dll"))
        {
            if(sdk!=null)
            {
                var dllPath=Path.Combine(DataDirectory,"Native","Everything64.dll");Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
                using var bytes=new MemoryStream();sdk.CopyTo(bytes);var payload=bytes.ToArray();
                if(!File.Exists(dllPath)||!System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dllPath)).SequenceEqual(System.Security.Cryptography.SHA256.HashData(payload)))File.WriteAllBytes(dllPath,payload);
                SearchService.ConfigureEverythingDll(dllPath);
            }
        }
        DispatcherUnhandledException += (_, args) =>
        {
            try { File.AppendAllText(Path.Combine(DataDirectory,"errors.log"), DateTime.Now + " " + args.Exception + Environment.NewLine); } catch { }
            if(Smoke){args.Handled=true;Shutdown(1);return;}
            MessageBox.Show("操作未完成：" + args.Exception.Message, "工作资料管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        var window = new MainWindow(Path.Combine(DataDirectory, "workspace.db"), GetArg("--library"));
        MainWindow = window;
        if (Smoke)
        {
            if(int.TryParse(GetArg("--smoke-width"),out var width)&&width>=1120&&width<=2000)window.Width=width;
            var output = GetArg("--snapshot") ?? Path.Combine(DataDirectory, "smoke.png");
            window.Loaded += async (_, _) =>
            {
                await window.Ready;
                await window.PrepareSmoke(GetArg("--smoke-view") ?? "files");
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var surface=(FrameworkElement)window.Content;
                var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(output)) encoder.Save(stream);
                File.WriteAllText(output + ".txt", window.SmokeSummary());
                Shutdown();
            };
        }
        window.Show();
        if (!Smoke) _ = Task.Run(UpdateClient.CheckOnStartup);
    }
    protected override void OnExit(ExitEventArgs e){singleInstance?.Dispose();base.OnExit(e);}
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
