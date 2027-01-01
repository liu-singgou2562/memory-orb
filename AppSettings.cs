using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MemoryOrb
{
    /// <summary>Small key=value settings file under %APPDATA%\MemoryOrb\config.ini.</summary>
    public sealed class AppSettings
    {
        public int X = int.MinValue;
        public int Y = int.MinValue;
        public string SaveDir = "";
        public bool AlwaysOnTop = true;
        public bool HintShown = false;
        public bool AutoDock = true;
        public string DockEdge = "";
        public int DockAnchor = int.MinValue;
        public string DockScreen = "";

        public static string ConfigDir
        {
            get
            {
                // Optional override for automated tests / portable runs; normal users keep %APPDATA%\MemoryOrb.
                string overrideDir = Environment.GetEnvironmentVariable("MEMORYORB_CONFIG_DIR");
                if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData)) appData = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(appData, "MemoryOrb");
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "config.ini"); }
        }

        public bool HasPosition
        {
            get { return X != int.MinValue && Y != int.MinValue; }
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            try
            {
                if (!File.Exists(ConfigPath)) return s;
                foreach (string raw in File.ReadAllLines(ConfigPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "X")
                    {
                        int v;
                        if (int.TryParse(value, out v)) s.X = v;
                    }
                    else if (key == "Y")
                    {
                        int v;
                        if (int.TryParse(value, out v)) s.Y = v;
                    }
                    else if (key == "SaveDir") s.SaveDir = value;
                    else if (key == "AlwaysOnTop") s.AlwaysOnTop = value != "0" && value.ToLowerInvariant() != "false";
                    else if (key == "HintShown") s.HintShown = value == "1" || value.ToLowerInvariant() == "true";
                    else if (key == "AutoDock") s.AutoDock = value != "0" && value.ToLowerInvariant() != "false";
                    else if (key == "DockEdge") s.DockEdge = value;
                    else if (key == "DockAnchor")
                    {
                        int v;
                        if (int.TryParse(value, out v)) s.DockAnchor = v;
                    }
                    else if (key == "DockScreen") s.DockScreen = value;
                }
            }
            catch
            {
                // A broken config simply falls back to defaults.
            }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                List<string> lines = new List<string>();
                lines.Add("# MemoryOrb settings");
                lines.Add("X=" + (HasPosition ? X.ToString() : ""));
                lines.Add("Y=" + (HasPosition ? Y.ToString() : ""));
                lines.Add("SaveDir=" + (SaveDir ?? "").Replace("\r", " ").Replace("\n", " "));
                lines.Add("AlwaysOnTop=" + (AlwaysOnTop ? "1" : "0"));
                lines.Add("HintShown=" + (HintShown ? "1" : "0"));
                lines.Add("AutoDock=" + (AutoDock ? "1" : "0"));
                lines.Add("DockEdge=" + (DockEdge ?? ""));
                lines.Add("DockAnchor=" + (DockAnchor == int.MinValue ? "" : DockAnchor.ToString()));
                lines.Add("DockScreen=" + (DockScreen ?? "").Replace("\r", " ").Replace("\n", " "));
                File.WriteAllLines(ConfigPath, lines.ToArray(), new UTF8Encoding(false));
            }
            catch
            {
                // Settings are a convenience; never crash over them.
            }
        }

        public string GetSaveDir()
        {
            if (!string.IsNullOrWhiteSpace(SaveDir)) return SaveDir;
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pictures)) pictures = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(pictures))
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) local = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(local, "MemoryOrb", "Screenshots");
            }
            return Path.Combine(pictures, "Screenshots");
        }
    }

    public enum AutoStartState
    {
        Disabled,
        Enabled,
        Broken
    }

    public static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "MemoryOrb";

        public static string GetCommand()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (key == null) return null;
                    return key.GetValue(ValueName) as string;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Extracts the executable path from a Run value such as "\"C:\...\MemoryOrb.exe\" --autostart".</summary>
        public static string ExtractExecutablePath(string command)
        {
            if (string.IsNullOrEmpty(command)) return null;
            string text = Environment.ExpandEnvironmentVariables(command.Trim());
            if (text.Length == 0) return null;
            if (text[0] == '"')
            {
                int endQuote = text.IndexOf('"', 1);
                if (endQuote <= 1) return null;
                return text.Substring(1, endQuote - 1);
            }
            // Unquoted legacy entries: cut at ".exe" so paths containing spaces still resolve.
            int exeIndex = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIndex > 0) return text.Substring(0, exeIndex + 4).Trim();
            return text;
        }

        public static AutoStartState GetState()
        {
            string command = GetCommand();
            if (string.IsNullOrWhiteSpace(command)) return AutoStartState.Disabled;
            string exePath = ExtractExecutablePath(command);
            if (string.IsNullOrEmpty(exePath)) return AutoStartState.Broken;
            try
            {
                if (!File.Exists(exePath)) return AutoStartState.Broken;
            }
            catch
            {
                return AutoStartState.Broken;
            }
            return AutoStartState.Enabled;
        }

        public static bool IsEnabled()
        {
            return GetState() == AutoStartState.Enabled;
        }

        public static string GetRegisteredTarget()
        {
            return ExtractExecutablePath(GetCommand());
        }

        public static void SetEnabled(bool enabled, string exePath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (key == null) throw new InvalidOperationException("无法打开启动项注册表键。");
                if (enabled)
                {
                    if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("无法确定程序路径。");
                    string fullPath = Path.GetFullPath(exePath);
                    key.SetValue(ValueName, "\"" + fullPath + "\" --autostart", RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }

        /// <summary>
        /// 如果注册表里的自启动项还在、但它指向的 exe 已经不存在（程序被移动、改名或清理），
        /// 就把启动项修复为当前正在运行的 exe。返回 true 表示执行了修复。
        /// </summary>
        public static bool RepairIfBroken(string exePath, out string previousTarget)
        {
            previousTarget = null;
            AutoStartState state = GetState();
            LogMessage("自检: 状态=" + state + " 注册表目标=[" + (GetRegisteredTarget() ?? "") + "] 当前程序=[" + exePath + "]");
            if (state != AutoStartState.Broken) return false;
            previousTarget = GetRegisteredTarget();
            try
            {
                SetEnabled(true, exePath);
            }
            catch (Exception ex)
            {
                LogMessage("修复失败: " + ex.GetType().Name + ": " + ex.Message);
                throw;
            }
            LogMessage("修复成功: [" + (previousTarget ?? "") + "] -> [" + exePath + "]");
            return true;
        }

        /// <summary>统一写入 %APPDATA%\MemoryOrb\autostart.log；日志失败绝不影响主流程。</summary>
        public static void LogMessage(string message)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.ConfigDir);
                string logPath = Path.Combine(AppSettings.ConfigDir, "autostart.log");
                try
                {
                    FileInfo info = new FileInfo(logPath);
                    if (info.Exists && info.Length > 32768) info.Delete();
                }
                catch
                {
                }
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + Environment.NewLine;
                File.AppendAllText(logPath, line, Encoding.UTF8);
            }
            catch
            {
                // Logging must never block startup.
            }
        }

        /// <summary>记录每次通过 --autostart 触发的启动，便于排查开机启动是否被 Windows 拉起。</summary>
        public static void LogAutoStartLaunch(string exePath)
        {
            LogMessage("开机自启动触发 pid=" + Process.GetCurrentProcess().Id + " exe=" + exePath);
        }
    }
}
