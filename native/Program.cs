using System;
using System.IO.Pipes;
using System.Threading;
using System.Windows.Forms;

namespace MouseHeatmapApp
{
    internal static class Program
    {
        private const string MutexName = "Global\\MouseHeatmapV3SingleInstance";
        private const string PipeName = "MouseHeatmapV3ShowPipe";

        [STAThread]
        private static void Main()
        {
            Win32Hook.EnableDpiAwareness();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    SignalExistingInstance();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                MainForm form = new MainForm();
                StartPipeListener(form);
                Application.Run(form);
            }
        }

        private static void SignalExistingInstance()
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(800);
                    client.WriteByte(1);
                }
            }
            catch
            {
            }
        }

        private static void StartPipeListener(MainForm form)
        {
            Thread t = new Thread(delegate()
            {
                while (!form.IsDisposed)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(PipeName, PipeDirection.In))
                        {
                            server.WaitForConnection();
                            server.ReadByte();
                            form.BringToFrontFromExternal();
                        }
                    }
                    catch
                    {
                        Thread.Sleep(200);
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
