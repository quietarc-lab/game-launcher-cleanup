using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace GameLauncherCleanup
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            return ApplicationRunner.Run(args);
        }
    }

    internal static class ApplicationRunner
    {
        public static int Run(string[] args)
        {
            CommandLineOptions options;
            try
            {
                options = CommandLineOptions.Parse(args);
            }
            catch (ArgumentException ex)
            {
                ErrorDisplay.Show("起動オプションを確認してください。", ex.Message);
                return 2;
            }

            if (options.ShowHelp)
            {
                ErrorDisplay.Show(
                    "Game Session Launcher",
                    "ショートカットから起動してください。\r\n\r\n" +
                    "--profile bluearchive|arknights|endfield\r\n" +
                    "--dry-run  終了要求を送らず、動作だけ記録します。\r\n" +
                    "--auto-start  ブルアカ/アークナイツの公式ランチャー開始をUIAで1回試行します。");
                return 0;
            }

            if (options.AutoStart && options.DryRun)
            {
                ErrorDisplay.Show("起動オプションを確認してください。", "--auto-start と --dry-run は同時に指定できません。");
                return 2;
            }
            if (options.AutoStart &&
                !String.Equals(options.ProfileName, "bluearchive", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(options.ProfileName, "arknights", StringComparison.OrdinalIgnoreCase))
            {
                ErrorDisplay.Show("起動オプションを確認してください。", "--auto-start は bluearchive または arknights でのみ使用できます。");
                return 2;
            }

            LogWriter logger = null;
            try
            {
                logger = new LogWriter();
                Profile profile = ProfileCatalog.Load(options.ProfileName);
                profile.Validate();

                bool created;
                string mutexName = "Local\\GameLauncherCleanup." + profile.Name;
                using (Mutex mutex = new Mutex(true, mutexName, out created))
                {
                    if (!created)
                    {
                        logger.Info(profile.Name, "ALREADY_RUNNING");
                        return 0;
                    }

                    SessionMonitor monitor = new SessionMonitor(profile, options.DryRun, options.AutoStart, logger);
                    return monitor.Run();
                }
            }
            catch (ProfileException ex)
            {
                if (logger != null)
                {
                    logger.Error(options.ProfileName ?? "unknown", "PROFILE_ERROR");
                }
                ErrorDisplay.Show("設定を確認してください。", ex.Message);
                return 3;
            }
            catch (FileNotFoundException ex)
            {
                if (logger != null)
                {
                    logger.Error(options.ProfileName ?? "unknown", "CONFIG_NOT_FOUND");
                }
                ErrorDisplay.Show("設定ファイルが見つかりません。", ex.Message);
                return 3;
            }
            catch (Exception ex)
            {
                if (logger != null)
                {
                    logger.Error(options.ProfileName ?? "unknown", "UNEXPECTED_ERROR");
                }
                ErrorDisplay.Show("起動できませんでした。", ex.Message);
                return 1;
            }
        }
    }

    internal sealed class CommandLineOptions
    {
        public string ProfileName { get; private set; }
        public bool DryRun { get; private set; }
        public bool AutoStart { get; private set; }
        public bool ShowHelp { get; private set; }

        private CommandLineOptions()
        {
        }

        public static CommandLineOptions Parse(string[] args)
        {
            CommandLineOptions result = new CommandLineOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (String.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
                {
                    result.ShowHelp = true;
                }
                else if (String.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
                {
                    result.DryRun = true;
                }
                else if (String.Equals(arg, "--auto-start", StringComparison.OrdinalIgnoreCase))
                {
                    result.AutoStart = true;
                }
                else if (String.Equals(arg, "--profile", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        throw new ArgumentException("--profile の値がありません。");
                    }
                    result.ProfileName = args[++i];
                }
                else
                {
                    throw new ArgumentException("不明なオプションです: " + arg);
                }
            }

            if (!result.ShowHelp && String.IsNullOrWhiteSpace(result.ProfileName))
            {
                throw new ArgumentException("--profile が必要です。");
            }
            return result;
        }
    }

    [DataContract]
    internal sealed class ProfileFile
    {
        [DataMember(Name = "profiles")]
        public List<Profile> Profiles { get; set; }
    }

    [DataContract]
    internal sealed class Profile
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "launcherPath")]
        public string LauncherPath { get; set; }

        [DataMember(Name = "gamePath")]
        public string GamePath { get; set; }

        [DataMember(Name = "closePaths")]
        public List<string> ClosePaths { get; set; }

        public void Validate()
        {
            if (String.IsNullOrWhiteSpace(Name) ||
                String.IsNullOrWhiteSpace(LauncherPath) ||
                String.IsNullOrWhiteSpace(GamePath) ||
                ClosePaths == null || ClosePaths.Count == 0)
            {
                throw new ProfileException("プロファイルの必須項目が不足しています。");
            }

            if (!File.Exists(LauncherPath))
            {
                throw new ProfileException("公式ランチャーが見つかりません。\r\n" + LauncherPath);
            }
            if (!File.Exists(GamePath))
            {
                throw new ProfileException("ゲーム本体が見つかりません。\r\n" + GamePath);
            }

            for (int i = 0; i < ClosePaths.Count; i++)
            {
                if (String.IsNullOrWhiteSpace(ClosePaths[i]))
                {
                    throw new ProfileException("終了対象のパスが空です。");
                }
            }
        }
    }

    internal sealed class ProfileException : Exception
    {
        public ProfileException(string message) : base(message)
        {
        }
    }

    internal static class ProfileCatalog
    {
        public static Profile Load(string name)
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles.json");
            if (!File.Exists(configPath))
            {
                throw new FileNotFoundException("profiles.json を実行ファイルと同じフォルダーに置いてください。", configPath);
            }

            ProfileFile file;
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(ProfileFile));
            using (FileStream stream = File.OpenRead(configPath))
            {
                file = serializer.ReadObject(stream) as ProfileFile;
            }

            if (file == null || file.Profiles == null)
            {
                throw new ProfileException("profiles.json の形式が正しくありません。");
            }

            for (int i = 0; i < file.Profiles.Count; i++)
            {
                if (String.Equals(file.Profiles[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return file.Profiles[i];
                }
            }

            throw new ProfileException("指定されたプロファイルがありません: " + name);
        }
    }

    internal sealed class SessionMonitor
    {
        private const int PollMilliseconds = 1000;
        private const int QuietMilliseconds = 15000;
        private const int CloseWaitMilliseconds = 10000;
        private const int LauncherGoneGraceMilliseconds = 8000;
        private const int LaunchFailureGraceMilliseconds = 30000;

        private readonly Profile profile;
        private readonly bool dryRun;
        private readonly bool autoStart;
        private readonly LogWriter logger;

        public SessionMonitor(Profile profile, bool dryRun, bool autoStart, LogWriter logger)
        {
            this.profile = profile;
            this.dryRun = dryRun;
            this.autoStart = autoStart;
            this.logger = logger;
        }

        public int Run()
        {
            logger.Info(profile.Name, dryRun ? "DRY_RUN_STARTED" : "STARTED");

            HashSet<string> baselineGameProcesses = ProcessInspector.IdentitySetForPath(profile.GamePath);
            if (autoStart && baselineGameProcesses.Count > 0)
            {
                logger.Info(profile.Name, "AUTO_START_SKIPPED_GAME_RUNNING");
                return 0;
            }

            Process launchedProcess;
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = profile.LauncherPath,
                    WorkingDirectory = Path.GetDirectoryName(profile.LauncherPath),
                    Arguments = autoStart ? "--force-renderer-accessibility=complete" : "",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Normal
                };
                launchedProcess = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                logger.Error(profile.Name, "LAUNCH_FAILED");
                ErrorDisplay.Show("公式ランチャーを起動できませんでした。", ex.Message);
                return 4;
            }

            UiaAutoStartController autoStartController = null;
            if (autoStart)
            {
                autoStartController = new UiaAutoStartController(profile, logger);
                autoStartController.Start();
            }

            bool gameStarted;
            try
            {
                gameStarted = WaitForGameStart(baselineGameProcesses, launchedProcess);
            }
            finally
            {
                if (autoStartController != null)
                {
                    autoStartController.Cancel();
                }
            }

            if (!gameStarted)
            {
                logger.Info(profile.Name, "NO_GAME_STARTED");
                return 0;
            }

            logger.Info(profile.Name, "GAME_STARTED");
            WaitForGameExit(baselineGameProcesses);
            logger.Info(profile.Name, "GAME_EXITED");

            if (dryRun)
            {
                logger.Info(profile.Name, "DRY_RUN_WOULD_CLOSE");
                return 0;
            }

            CloseLauncherProcesses();
            return 0;
        }

        private bool WaitForGameStart(HashSet<string> baselineGameProcesses, Process launchedProcess)
        {
            DateTime startTime = DateTime.UtcNow;
            DateTime noLauncherSince = DateTime.MinValue;
            bool launcherObserved = false;

            while (true)
            {
                List<ProcessInfo> gameProcesses = ProcessInspector.FindByPath(profile.GamePath);
                if (HasNewProcess(gameProcesses, baselineGameProcesses))
                {
                    return true;
                }

                bool launcherPresent = ProcessInspector.FindByPaths(profile.ClosePaths).Count > 0;
                if (launcherPresent)
                {
                    launcherObserved = true;
                    noLauncherSince = DateTime.MinValue;
                }
                else if (launcherObserved)
                {
                    if (noLauncherSince == DateTime.MinValue)
                    {
                        noLauncherSince = DateTime.UtcNow;
                    }
                    else if ((DateTime.UtcNow - noLauncherSince).TotalMilliseconds >= LauncherGoneGraceMilliseconds)
                    {
                        return false;
                    }
                }
                else if ((DateTime.UtcNow - startTime).TotalMilliseconds >= LaunchFailureGraceMilliseconds &&
                         HasExited(launchedProcess))
                {
                    return false;
                }

                Thread.Sleep(PollMilliseconds);
            }
        }

        private void WaitForGameExit(HashSet<string> baselineGameProcesses)
        {
            DateTime noGameSince = DateTime.MinValue;
            while (true)
            {
                List<ProcessInfo> gameProcesses = ProcessInspector.FindByPath(profile.GamePath);
                bool active = HasNewProcess(gameProcesses, baselineGameProcesses);
                if (active)
                {
                    noGameSince = DateTime.MinValue;
                }
                else
                {
                    if (noGameSince == DateTime.MinValue)
                    {
                        noGameSince = DateTime.UtcNow;
                    }
                    else if ((DateTime.UtcNow - noGameSince).TotalMilliseconds >= QuietMilliseconds)
                    {
                        return;
                    }
                }

                Thread.Sleep(PollMilliseconds);
            }
        }

        private void CloseLauncherProcesses()
        {
            List<ProcessInfo> targets = ProcessInspector.FindByPaths(profile.ClosePaths);
            if (targets.Count == 0)
            {
                logger.Info(profile.Name, "LAUNCHER_ALREADY_CLOSED");
                return;
            }

            HashSet<int> processIds = new HashSet<int>();
            for (int i = 0; i < targets.Count; i++)
            {
                processIds.Add(targets[i].Id);
            }

            int windowCount = WindowCloser.RequestClose(processIds);
            for (int i = 0; i < targets.Count; i++)
            {
                try
                {
                    using (Process process = Process.GetProcessById(targets[i].Id))
                    {
                        process.CloseMainWindow();
                    }
                }
                catch
                {
                    // The process may have exited after the snapshot. The final check decides success.
                }
            }

            logger.Info(profile.Name, windowCount > 0 ? "CLOSE_REQUESTED" : "CLOSE_REQUESTED_NO_WINDOW");
            DateTime waitStart = DateTime.UtcNow;
            while ((DateTime.UtcNow - waitStart).TotalMilliseconds < CloseWaitMilliseconds)
            {
                if (ProcessInspector.FindByPaths(profile.ClosePaths).Count == 0)
                {
                    logger.Info(profile.Name, "CLOSE_SUCCEEDED");
                    return;
                }
                Thread.Sleep(PollMilliseconds);
            }

            logger.Error(profile.Name, "CLOSE_FAILED_LEFT_RUNNING");
        }

        private static bool HasNewProcess(List<ProcessInfo> current, HashSet<string> baseline)
        {
            for (int i = 0; i < current.Count; i++)
            {
                if (!baseline.Contains(current[i].IdentityKey))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasExited(Process process)
        {
            if (process == null)
            {
                return true;
            }
            try
            {
                return process.HasExited;
            }
            catch
            {
                return true;
            }
        }
    }

    internal sealed class ProcessInfo
    {
        public int Id { get; set; }
        public long StartTicks { get; set; }
        public string Path { get; set; }

        public string IdentityKey
        {
            get
            {
                return Id.ToString(CultureInfo.InvariantCulture) + ":" +
                       StartTicks.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    internal static class ProcessInspector
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryFullProcessImageName(
            IntPtr processHandle,
            int flags,
            StringBuilder exeName,
            ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public static HashSet<string> IdentitySetForPath(string expectedPath)
        {
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<ProcessInfo> processes = FindByPath(expectedPath);
            for (int i = 0; i < processes.Count; i++)
            {
                result.Add(processes[i].IdentityKey);
            }
            return result;
        }

        public static List<ProcessInfo> FindByPath(string expectedPath)
        {
            return FindByPaths(new[] { expectedPath });
        }

        public static List<ProcessInfo> FindByPaths(IEnumerable<string> expectedPaths)
        {
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in expectedPaths)
            {
                paths.Add(path);
            }

            List<ProcessInfo> result = new List<ProcessInfo>();
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch
            {
                return result;
            }

            for (int i = 0; i < processes.Length; i++)
            {
                using (Process process = processes[i])
                {
                    string path = PathForProcess(process.Id);
                    if (String.IsNullOrEmpty(path) || !paths.Contains(path))
                    {
                        continue;
                    }

                    long startTicks = 0;
                    try
                    {
                        startTicks = process.StartTime.Ticks;
                    }
                    catch
                    {
                        startTicks = 0;
                    }

                    result.Add(new ProcessInfo
                    {
                        Id = process.Id,
                        StartTicks = startTicks,
                        Path = path
                    });
                }
            }

            return result;
        }

        public static string PathForProcess(int processId)
        {
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                StringBuilder buffer = new StringBuilder(32768);
                int size = buffer.Capacity;
                if (QueryFullProcessImageName(handle, 0, buffer, ref size))
                {
                    return buffer.ToString();
                }
            }
            finally
            {
                CloseHandle(handle);
            }

            return null;
        }
    }

    internal static class WindowCloser
    {
        private const uint WmClose = 0x0010;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

        public static int RequestClose(HashSet<int> processIds)
        {
            int count = 0;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint processId;
                GetWindowThreadProcessId(hWnd, out processId);
                if (processIds.Contains((int)processId) && PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero))
                {
                    count++;
                }
                return true;
            }, IntPtr.Zero);
            return count;
        }
    }

    internal sealed class LogWriter
    {
        private readonly string rootDirectory;
        private readonly object sync = new object();

        public LogWriter()
        {
            rootDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameLauncherCleanup",
                "logs");
            Directory.CreateDirectory(rootDirectory);
            PurgeOldLogs();
        }

        public void Info(string profile, string eventName)
        {
            Write("INFO", profile, eventName);
        }

        public void Error(string profile, string eventName)
        {
            Write("ERROR", profile, eventName);
        }

        private void Write(string level, string profile, string eventName)
        {
            try
            {
                string fileName = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log";
                string path = Path.Combine(rootDirectory, fileName);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                    "\t" + level + "\t" + profile + "\t" + eventName + Environment.NewLine;
                lock (sync)
                {
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch
            {
                // Logging must never prevent the game launcher from being used.
            }
        }

        private void PurgeOldLogs()
        {
            try
            {
                DateTime cutoff = DateTime.Now.AddDays(-14);
                string[] files = Directory.GetFiles(rootDirectory, "*.log", SearchOption.TopDirectoryOnly);
                for (int i = 0; i < files.Length; i++)
                {
                    if (File.GetLastWriteTime(files[i]) < cutoff)
                    {
                        File.Delete(files[i]);
                    }
                }
            }
            catch
            {
                // Old log cleanup is best effort.
            }
        }
    }

    internal static class ErrorDisplay
    {
        public static void Show(string title, string message)
        {
            try
            {
                MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch
            {
                // There is no console by design.
            }
        }
    }
}
