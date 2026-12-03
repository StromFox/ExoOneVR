using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

[assembly: AssemblyTitle("Exo One VR Launcher")]
[assembly: AssemblyCompany("StromFox")]
[assembly: AssemblyProduct("Exo One VR")]

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var root = Option(args, "--install-root") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StromFox", "Exo One VR");
        var setup = new Setup(root);
        try
        {
            var source = Option(args, "--game");
            var update = Option(args, "--apply-update");
            var cleanup = Option(args, "--cleanup-update");
            if (update != null)
            {
                if (!setup.IsUpdateFile(Assembly.GetExecutingAssembly().Location) || !setup.Installed || setup.UninstallPending)
                    throw new InvalidOperationException("The existing Exo One VR installation could not be found.");
                WaitForLauncher(update);
                source = setup.InstalledGameFolder;
            }
            if (cleanup != null && setup.IsUpdateFile(cleanup))
            {
                try
                {
                    WaitForLauncher(Option(args, "--cleanup-process"));
                    Setup.RejectLinks(cleanup);
                    File.Delete(cleanup);
                }
                catch (Exception error) { Trace.WriteLine(error); }
            }
            if (args.Contains("--install"))
            {
                setup.Install(source ?? Setup.FindSteamGame(), !args.Contains("--no-shortcuts"));
                return 0;
            }
            if (args.Contains("--launch"))
            {
                var separator = Array.IndexOf(args, "--");
                setup.Launch(separator < 0 ? new string[0] : args.Skip(separator + 1));
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LauncherWindow(setup, source ?? Setup.FindSteamGame(), !args.Contains("--no-shortcuts"), update != null));
            return 0;
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            if (args.Contains("--install") || args.Contains("--launch"))
                return 1;
            MessageBox.Show(error.Message, "Exo One VR", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void WaitForLauncher(string value)
    {
        int id;
        if (!int.TryParse(value, out id) || id <= 0)
            throw new ArgumentException("The previous launcher process could not be identified.");
        Process previous;
        try { previous = Process.GetProcessById(id); }
        catch (ArgumentException) { return; }
        using (previous)
            if (!previous.WaitForExit(30000))
                throw new InvalidOperationException("Close the other Exo One VR launcher window and try the update again.");
    }

    private static string Option(string[] args, string key)
    {
        int index = Array.IndexOf(args, key);
        if (index < 0 || (Array.IndexOf(args, "--") >= 0 && index > Array.IndexOf(args, "--"))) return null;
        if (index + 1 == args.Length) throw new ArgumentException("Missing value for " + key);
        return args[index + 1];
    }
}

internal sealed class Setup
{
    private const string AppId = "773370";
    private const string SteamBuild = "16676923";
    private readonly string root;
    private string Record { get { return Path.Combine(root, "in-place.json"); } }
    private string PendingRecord { get { return Path.Combine(root, "uninstalling-in-place.json"); } }
    private string Preloader { get { return Path.Combine(root, "BepInEx", "core", "BepInEx.Preloader.dll"); } }
    public string Log { get { return Path.Combine(root, "setup.log"); } }
    public bool Installed { get { return File.Exists(Record); } }
    public bool UninstallPending { get { return File.Exists(PendingRecord); } }
    public bool CanUninstall { get { return Installed || UninstallPending; } }
    public string VrFolder { get { return root; } }
    public string LauncherPath { get { return Path.Combine(root, "Exo One VR Launcher.exe"); } }
    internal string InstalledGameFolder { get { return ReadRecord(Record).Source; } }
    public bool Current
    {
        get
        {
            var version = Path.Combine(root, "version.txt");
            if (UninstallPending || !Installed || !File.Exists(version) || File.ReadAllText(version).Trim() != Version ||
                !File.Exists(Preloader) || !File.Exists(Path.Combine(root, "BepInEx", "plugins", "ExoOneVR", "ExoOneVR.dll")))
                return false;
            var installation = ReadRecord(Record);
            return IsGame(installation.Source) && installation.Files.Keys.All(file => File.Exists(Path.Combine(installation.Source, file)));
        }
    }

    internal static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
    public Setup(string root) { this.root = Path.GetFullPath(root); }

    public void Install(string source, bool shortcuts, IProgress<InstallProgress> progress = null)
    {
        if (!IsGame(source)) throw new InvalidOperationException("Choose the folder for a legitimate Steam copy of Exo One.");
        using (var mutex = new Mutex(false, @"Local\StromFox.ExoOneVR.Setup"))
        {
            try { if (!mutex.WaitOne(0)) throw new InvalidOperationException("Another Exo One VR setup is running."); }
            catch (AbandonedMutexException) { }
            try { InstallFiles(source, shortcuts, progress); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private void InstallFiles(string source, bool shortcuts, IProgress<InstallProgress> progress)
    {
        RejectLinks(root);
        Directory.CreateDirectory(root);
        var gameDirectory = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        if (IsWithin(root, gameDirectory) || IsWithin(gameDirectory, root))
            throw new InvalidOperationException("Choose an install folder separate from the original Steam game.");
        if (IsGameRunning(gameDirectory)) throw new InvalidOperationException("Close Exo One before installing VR.");
        if (UninstallPending) throw new InvalidOperationException("Finish uninstalling Exo One VR before installing again.");
        var versionPath = Path.Combine(root, "version.txt");
        RejectLinks(versionPath);
        System.Version installedVersion;
        if (Installed && File.Exists(versionPath) && System.Version.TryParse(File.ReadAllText(versionPath).Trim(), out installedVersion) &&
            installedVersion > System.Version.Parse(Version))
            throw new InvalidOperationException("Open the newer installed launcher from the Exo One VR shortcut.");

        string directory = Path.Combine(root, "Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var script = Path.Combine(directory, "Install-InPlace.ps1");
            var plugin = Path.Combine(directory, "ExoOneVR.dll");
            var launcher = LauncherPath;
            var current = Assembly.GetExecutingAssembly().Location;
            string replacement = null;
            RejectLinks(Log);
            if (!string.Equals(current, launcher, StringComparison.OrdinalIgnoreCase))
            {
                RejectLinks(launcher);
                if (File.Exists(launcher))
                {
                    try { using (File.Open(launcher, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                    catch (IOException error) { throw new IOException("Close the other Exo One VR launcher window and retry setup.", error); }
                }
                replacement = Path.Combine(directory, "Launcher.exe");
                File.Copy(current, replacement);
            }
            Extract("Install-InPlace.ps1", script);
            Extract("VrPayload.ps1", Path.Combine(directory, "VrPayload.ps1"));
            Extract("ExoOneVR.dll", plugin);
            RunStaging(script, gameDirectory, directory, plugin, progress);

            Report(progress, new InstallProgress(95, "Installing the launcher and shortcuts"));
            if (replacement != null)
            {
                RejectLinks(launcher);
                File.Copy(replacement, launcher, true);
            }
            if (shortcuts)
            {
                CreateShortcut(launcher, root, Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                CreateShortcut(launcher, root, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            }
            var license = Path.Combine(root, "LICENSE.txt");
            RejectLinks(license);
            Extract("LICENSE", license);
            File.WriteAllText(versionPath, Version);
            Report(progress, new InstallProgress(100, "Installation complete"));
        }
        catch (Exception error)
        {
            File.AppendAllText(Log, Environment.NewLine + error + Environment.NewLine);
            throw;
        }
        finally
        {
            // Only this call's private staging directory is eligible for removal.
            if (!IsWithin(directory, root)) throw new InvalidOperationException("Setup path escaped its install folder.");
            RejectLinks(directory);
            Directory.Delete(directory, true);
        }
    }

    public bool IsUpdateFile(string path)
    {
        return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), root.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(Path.GetFileName(path), @"\AUpdate-[a-f0-9]{32}\.exe\z");
    }

    public void StartUpdate(string path, bool shortcuts)
    {
        if (!Installed || UninstallPending)
            throw new InvalidOperationException("Install Exo One VR before applying an update.");
        if (IsGameRunning(InstalledGameFolder))
            throw new InvalidOperationException("Close Exo One before installing the update.");
        StartLauncher(path, "--apply-update " + Process.GetCurrentProcess().Id, shortcuts);
    }

    public void OpenUpdatedLauncher(bool shortcuts)
    {
        var current = Assembly.GetExecutingAssembly().Location;
        StartLauncher(LauncherPath, "--cleanup-process " + Process.GetCurrentProcess().Id +
            " --cleanup-update " + Quote(current), shortcuts);
    }

    private void StartLauncher(string path, string options, bool shortcuts)
    {
        RejectLinks(path);
        var arguments = options + " --install-root " + Quote(root) + (shortcuts ? "" : " --no-shortcuts");
        using (var process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false, WorkingDirectory = root }))
            if (process == null) throw new IOException("Windows could not open the updated launcher.");
    }

    private void RunStaging(string script, string source, string directory, string plugin, IProgress<InstallProgress> progress)
    {
        var powershellHome = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
        var powershell = Path.Combine(powershellHome, "powershell.exe");
        var args = new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            "-GamePath", source, "-InstallRoot", root, "-WorkDirectory", directory, "-Plugin", plugin, "-ReportProgress" };
        var info = new ProcessStartInfo(powershell, string.Join(" ", args.Select(Quote)))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        info.EnvironmentVariables["PSModulePath"] = Path.Combine(powershellHome, "Modules");
        using (var process = new Process { StartInfo = info })
        using (var log = new StreamWriter(Log, false, Encoding.UTF8))
        {
            const string errorPrefix = "EXO_SETUP_ERROR|";
            string setupError = null;
            log.AutoFlush = true;
            DataReceivedEventHandler write = (sender, data) => { if (data.Data != null) lock (log) log.WriteLine(data.Data); };
            process.OutputDataReceived += (sender, data) =>
            {
                write(sender, data);
                InstallProgress status;
                if (InstallProgress.TryParse(data.Data, out status)) Report(progress, status);
                else if (data.Data != null && data.Data.StartsWith(errorPrefix, StringComparison.Ordinal))
                    setupError = data.Data.Substring(errorPrefix.Length);
            };
            process.ErrorDataReceived += write;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException(setupError ?? "Setup failed. Open the setup log for details.");
        }
    }

    private static void Report(IProgress<InstallProgress> progress, InstallProgress status)
    {
        if (progress != null) progress.Report(status);
    }

    private static void CreateShortcut(string launcher, string directory, string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Windows could not locate a folder for the launcher shortcut.");
        var shellType = Type.GetTypeFromProgID("WScript.Shell", true);
        dynamic shell = Activator.CreateInstance(shellType);
        string path = Path.Combine(folder, "Exo One VR.lnk");
        dynamic shortcut = shell.CreateShortcut(path);
        if (File.Exists(path) && !string.Equals((string)shortcut.TargetPath, launcher, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A different shortcut named Exo One VR already exists in " + folder + ".");
        shortcut.TargetPath = launcher;
        shortcut.WorkingDirectory = directory;
        shortcut.Description = "Exo One VR Launcher";
        shortcut.IconLocation = launcher + ",0";
        shortcut.Save();

        string oldPath = Path.Combine(folder, "Exo One VR - StromFox.lnk");
        if (File.Exists(oldPath) && string.Equals((string)shell.CreateShortcut(oldPath).TargetPath, launcher, StringComparison.OrdinalIgnoreCase))
            File.Delete(oldPath);
    }

    public void Launch(IEnumerable<string> args)
    {
        using (var mutex = new Mutex(false, @"Local\StromFox.ExoOneVR.Setup"))
        {
            try { if (!mutex.WaitOne(0)) throw new InvalidOperationException("Wait for the other Exo One VR setup to finish."); }
            catch (AbandonedMutexException) { }
            try
            {
                if (!Current) throw new InvalidOperationException("Finish setting up Exo One VR first.");
                var installation = ReadRecord(Record);
                var registered = FindSteamGame();
                if (registered == null || !string.Equals(Path.GetFullPath(registered).TrimEnd('\\'), installation.Source, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Steam's game folder has changed. Uninstall VR and run setup again.");
                var steamApps = new DirectoryInfo(installation.Source).Parent.Parent;
                var manifest = Path.Combine(steamApps.FullName, "appmanifest_" + AppId + ".acf");
                if (!File.Exists(manifest) || !Regex.IsMatch(File.ReadAllText(manifest), @"(?m)^\s*""buildid""\s+""" + SteamBuild + "\""))
                    throw new InvalidOperationException("This version of Exo One VR requires Steam build " + SteamBuild + ".");
                if (IsGameRunning(installation.Source)) throw new InvalidOperationException("Exo One is already running.");
                foreach (var entry in installation.Files)
                {
                    var path = Path.GetFullPath(Path.Combine(installation.Source, entry.Key));
                    if (!IsWithin(path, installation.Source)) throw new InvalidOperationException("The VR file record is invalid.");
                    RejectLinks(path);
                    using (var stream = File.OpenRead(path))
                    using (var sha = SHA256.Create())
                        if (!string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), entry.Value, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("A VR file has changed. Check " + entry.Key + " before launching.");
                }
                var steam = FindSteamClient();
                if (steam == null) throw new InvalidOperationException("Windows could not find Steam.");
                RejectLinks(Preloader);
                RejectLinks(Path.Combine(root, "output_log.txt"));
                var launched = Process.Start(new ProcessStartInfo(steam, "-applaunch " + AppId + " " + GameArguments(args))
                {
                    WorkingDirectory = Path.GetDirectoryName(steam),
                    UseShellExecute = false
                });
                launched.Dispose();
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    internal string GameArguments(IEnumerable<string> args)
    {
        var options = new[] { "--doorstop-enabled", "true", "--doorstop-target-assembly", Preloader,
            "-logFile", Path.Combine(root, "output_log.txt") };
        return string.Join(" ", options.Concat(args).Select(Quote));
    }

    private sealed class InstallRecord
    {
        public int AppId { get; set; }
        public string SteamBuild { get; set; }
        public string Source { get; set; }
        public Dictionary<string, string> Files { get; set; }
    }

    private static InstallRecord ReadRecord(string file)
    {
        RejectLinks(file);
        var record = new JavaScriptSerializer().Deserialize<InstallRecord>(File.ReadAllText(file));
        if (record == null || record.AppId.ToString() != AppId || record.SteamBuild != SteamBuild ||
            string.IsNullOrWhiteSpace(record.Source) || !Path.IsPathRooted(record.Source) || record.Files == null || record.Files.Count != 5)
            throw new InvalidOperationException("The Exo One VR install record is invalid.");
        return record;
    }

    public void BeginUninstall()
    {
        if (!CanUninstall) throw new InvalidOperationException("The VR installation could not be found.");
        if (IsGameRunning(ReadRecord(UninstallPending ? PendingRecord : Record).Source))
            throw new InvalidOperationException("Close Exo One before uninstalling.");
        var directory = Path.Combine(Path.GetTempPath(), "ExoOneVR-Uninstall-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(directory, "Uninstall.ps1");
        var powershellHome = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
        var arguments = new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            "-InstallRoot", root, "-LauncherProcessId", Process.GetCurrentProcess().Id.ToString(), "-RemoveScript" };
        var info = new ProcessStartInfo(Path.Combine(powershellHome, "powershell.exe"), string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
        };
        info.EnvironmentVariables["PSModulePath"] = Path.Combine(powershellHome, "Modules");
        try
        {
            Directory.CreateDirectory(directory);
            Extract("Uninstall.ps1", script);
            Extract("VrPayload.ps1", Path.Combine(directory, "VrPayload.ps1"));
            Process.Start(info).Dispose();
        }
        catch
        {
            File.Delete(script);
            File.Delete(Path.Combine(directory, "VrPayload.ps1"));
            Directory.Delete(directory);
            throw;
        }
    }

    private static bool IsGameRunning(string source)
    {
        var executable = Path.Combine(source, "EXO ONE.exe");
        foreach (var process in Process.GetProcessesByName("EXO ONE"))
            using (process)
                try { if (string.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)) return true; }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { return true; }
        return false;
    }

    public static string FindSteamGame()
    {
        var uninstall = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 773370", "InstallLocation", null) as string;
        if (IsGame(uninstall)) return uninstall;
        var steamClient = FindSteamClient();
        if (steamClient == null) return null;
        var steam = Path.GetDirectoryName(steamClient);
        var libraries = new List<string> { steam };
        string index = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(index))
            foreach (Match match in Regex.Matches(File.ReadAllText(index), "\"path\"\\s+\"([^\"]+)\""))
                libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
        foreach (var library in libraries)
        {
            var steamapps = Path.Combine(library, "steamapps");
            var manifest = Path.Combine(steamapps, "appmanifest_773370.acf");
            if (!File.Exists(manifest)) continue;
            var name = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
            if (!name.Success) continue;
            var directory = Path.Combine(steamapps, "common", name.Groups[1].Value);
            if (IsGame(directory)) return directory;
        }
        return null;
    }

    private static string FindSteamClient()
    {
        var userPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        var machinePath = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        return new[] { userPath, machinePath }.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.Combine(Path.GetFullPath(path), "steam.exe")).FirstOrDefault(File.Exists);
    }

    private static bool IsGame(string directory)
    {
        return !string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, "EXO ONE.exe")) &&
            File.Exists(Path.Combine(directory, "EXO ONE_Data", "Managed", "Assembly-CSharp.dll"));
    }

    private static bool IsWithin(string path, string parent)
    {
        string prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        return string.Equals(path, prefix, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static void RejectLinks(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("The setup path points to a symbolic link.");
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("The setup path points to a symbolic link or junction.");
    }

    private static void Extract(string name, string path)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var output = File.Create(path))
            input.CopyTo(output);
    }

    internal static string Quote(string value)
    {
        // Escape slashes before quotes and at the end of a Windows command-line argument.
        return "\"" + Regex.Replace(value, "(\\\\*)\"|\\\\+$", m => m.Value.EndsWith("\"")
            ? new string('\\', 2 * m.Groups[1].Length + 1) + "\"" : m.Value + m.Value) + "\"";
    }
}

internal struct InstallProgress
{
    public readonly int Percent;
    public readonly string Message;
    public InstallProgress(int percent, string message) { Percent = percent; Message = message; }

    public static bool TryParse(string line, out InstallProgress result)
    {
        result = default(InstallProgress);
        if (line == null || !line.StartsWith("EXO_SETUP_PROGRESS|", StringComparison.Ordinal)) return false;
        var parts = line.Split(new[] { '|' }, 3);
        int percent;
        if (parts.Length != 3 || !int.TryParse(parts[1], out percent) || percent < 0 || percent > 100) return false;
        result = new InstallProgress(percent, parts[2]);
        return true;
    }
}
