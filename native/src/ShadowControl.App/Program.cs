using System.IO.Pipes;
using System.Text;
using ShadowControl.App.Config;
using ShadowControl.App.Forms;
using ShadowControl.App.Interop;
using ShadowControl.App.SelfTest;
using ShadowControl.App.Services;
using ShadowControl.Hardware.Services;

namespace ShadowControl.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\ShadowControl_SingleInstance_Mutex";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool selfTest = args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase));
        bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        if (selfTest)
        {
            if (!Console.IsOutputRedirected)
            {
                _ = Win32Native.AttachConsole(Win32Native.AttachParentProcess);
            }
            return SelfTestRunner.Run();
        }

        using var singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!startMinimized)
            {
                NotifyRunningInstanceToShow();
            }
            return 0;
        }

        try
        {
            using var hardware = new HardwareControlService();
            var configStore = new AppConfigStore();
            using var controller = new AppHostController(hardware, configStore);

            // Cold-start read-only rule: read live hardware & config without issuing any write commands.
            _ = controller.InitializeReadOnly(windowVisible: !startMinimized);

            using var mainForm = new MainForm(controller, startMinimized: startMinimized, selfTestMode: false);
            Application.Run(mainForm);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"ShadowControl 启动失败：{ex.Message}",
                "ShadowControl 错误",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            try
            {
                singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if already released.
            }
        }
    }

    private static void NotifyRunningInstanceToShow()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", MainForm.SingleInstancePipeName, PipeDirection.Out);
            client.Connect(timeout: 1200);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine("SHOW");
        }
        catch
        {
            // Existing instance might be starting up or shutting down; ignore silently.
        }
    }
}
