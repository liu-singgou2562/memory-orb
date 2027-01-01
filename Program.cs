using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MemoryOrb
{
    internal static class Program
    {
        private const string MutexName = "Local\\MemoryOrb.SingleInstance";

        [STAThread]
        private static void Main(string[] args)
        {
            bool startElevated = HasArg(args, "--elevated");
            bool autoStart = HasArg(args, "--autostart");

            Mutex mutex = null;
            bool owned = false;
            try
            {
                bool createdNew;
                try
                {
                    mutex = new Mutex(true, MutexName, out createdNew);
                }
                catch (AbandonedMutexException)
                {
                    // The previous instance is gone; retry creating the mutex.
                    createdNew = true;
                    mutex = new Mutex(true, MutexName, out createdNew);
                }
                owned = createdNew;

                if (!owned)
                {
                    if (!startElevated)
                    {
                        mutex.Dispose();
                        return;
                    }

                    // The old, non-elevated instance closes itself right after launching us.
                    // Give it a few seconds to release the mutex.
                    for (int attempt = 0; attempt < 30 && !owned; attempt++)
                    {
                        Thread.Sleep(150);
                        try
                        {
                            owned = mutex.WaitOne(0);
                        }
                        catch (AbandonedMutexException)
                        {
                            owned = true;
                        }
                    }
                    if (!owned)
                    {
                        mutex.Dispose();
                        return;
                    }
                }

                Run(autoStart);
            }
            catch (Exception ex)
            {
                LogCrash(ex);
                MessageBox.Show("MemoryOrb 启动失败：\n\n" + ex.Message, "MemoryOrb",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (mutex != null)
                {
                    if (owned)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
            }
        }

        private static void Run(bool autoStart)
        {
            if (autoStart)
            {
                try { AutoStart.LogAutoStartLaunch(Application.ExecutablePath); } catch { }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            AppSettings settings = AppSettings.Load();
            Application.Run(new BallForm(settings, autoStart));
        }

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            LogCrash(e.Exception);
            MessageBox.Show("MemoryOrb 遇到了一点问题：\n\n" + e.Exception.Message, "MemoryOrb",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            LogCrash(e.ExceptionObject as Exception);
        }

        private static bool HasArg(string[] args, string value)
        {
            if (args == null) return false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void LogCrash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.ConfigDir);
                string text = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " +
                              (ex == null ? "未知错误" : ex.ToString()) + Environment.NewLine;
                File.AppendAllText(Path.Combine(AppSettings.ConfigDir, "crash.log"), text, Encoding.UTF8);
            }
            catch
            {
                // Logging must never mask the original failure.
            }
        }
    }
}
