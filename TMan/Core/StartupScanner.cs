using System.Diagnostics;
using System.Windows.Media;
using Microsoft.Win32;

namespace TMan.Core;

public enum StartupKind { Registry, RunOnce, Policy, Folder, Task }

public sealed class StartupRaw
{
    public StartupKind Kind;
    public string Name = "";
    public string Command = "";
    public string? FilePath;
    public string Location = "";
    public string Scope = "";
    public bool Enabled = true;
    public bool CanToggle;
    public DateTime? DisabledAt;
    public string? Publisher, Description, Version;
    public ImageSource? Icon;
    public bool FileExists;
    public bool IsMicrosoft;
    public string? TaskPath;
    public string? TaskTrigger;

    // registry source (for delete / regedit)
    public RegistryHive Hive;
    public string? RegKey;
    public string? RegValue;
    public RegistryView View = RegistryView.Registry64;
    // StartupApproved
    public RegistryHive ApprovedHive;
    public string? ApprovedKey;
    public string? ApprovedValue;
    // folder
    public string? ShortcutFile;
}

/// <summary>Finds autostart entries: Run/RunOnce keys, policies, startup folders and logon/boot scheduled tasks.</summary>
public static class StartupScanner
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string PolicyRunPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run";
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupRaw> Scan()
    {
        var list = new List<StartupRaw>();
        ScanRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, RunPath, "Run", StartupKind.Registry, "Поточний користувач");
        ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, RunPath, "Run", StartupKind.Registry, "Усі користувачі");
        ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, RunPath, "Run32", StartupKind.Registry, "Усі користувачі (32-біт)");
        ScanRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, RunOncePath, null, StartupKind.RunOnce, "Поточний користувач");
        ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, RunOncePath, null, StartupKind.RunOnce, "Усі користувачі");
        ScanRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, PolicyRunPath, null, StartupKind.Policy, "Поточний користувач");
        ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, PolicyRunPath, null, StartupKind.Policy, "Усі користувачі");
        ScanFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Поточний користувач");
        ScanFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Усі користувачі");
        try { ScanTasks(list); } catch { /* Task Scheduler unavailable */ }

        var versionCache = new Dictionary<string, FileVersionInfo?>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
        {
            e.FilePath ??= ExtractPath(e.Command);
            e.FileExists = e.FilePath != null && File.Exists(e.FilePath);
            if (!e.FileExists || e.FilePath == null) continue;
            if (!versionCache.TryGetValue(e.FilePath, out var fvi))
            {
                try { fvi = FileVersionInfo.GetVersionInfo(e.FilePath); } catch { fvi = null; }
                versionCache[e.FilePath] = fvi;
            }
            e.Publisher = string.IsNullOrWhiteSpace(fvi?.CompanyName) ? null : fvi.CompanyName.Trim();
            e.Description = string.IsNullOrWhiteSpace(fvi?.FileDescription) ? null : fvi.FileDescription.Trim();
            e.Version = fvi?.FileVersion;
            e.Icon = ProcessCollector.LoadIcon(e.FilePath);
            if (e.Kind != StartupKind.Task)
                e.IsMicrosoft = e.Publisher?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true;
        }
        return list;
    }

    private static string HiveName(RegistryHive h) => h == RegistryHive.CurrentUser ? "HKCU" : "HKLM";

    private static void ScanRun(List<StartupRaw> list, RegistryHive hive, RegistryView view, string path,
        string? approvedSub, StartupKind kind, string scope)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(path);
            if (key == null) return;
            string displayPath = (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine)
                ? path.Replace(@"Software\", @"Software\WOW6432Node\")
                : path;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string cmd) continue;
                var e = new StartupRaw
                {
                    Kind = kind,
                    Name = string.IsNullOrEmpty(name) ? "(за замовчуванням)" : name,
                    Command = cmd,
                    Location = $@"{HiveName(hive)}\{displayPath}",
                    Scope = scope,
                    Hive = hive, RegKey = path, RegValue = name, View = view,
                };
                if (approvedSub != null)
                {
                    e.CanToggle = true;
                    e.ApprovedHive = hive;
                    e.ApprovedKey = ApprovedBase + approvedSub;
                    e.ApprovedValue = name;
                    ReadApproved(e);
                }
                list.Add(e);
            }
        }
        catch { /* access denied */ }
    }

    private static void ScanFolder(List<StartupRaw> list, string folder, RegistryHive hive, string scope)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fn = Path.GetFileName(file);
            if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var e = new StartupRaw
            {
                Kind = StartupKind.Folder,
                Name = Path.GetFileNameWithoutExtension(file),
                Command = file,
                Location = folder,
                Scope = scope,
                ShortcutFile = file,
                CanToggle = true,
                ApprovedHive = hive,
                ApprovedKey = ApprovedBase + "StartupFolder",
                ApprovedValue = fn,
            };
            if (fn.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var (target, args) = ResolveShortcut(file);
                if (!string.IsNullOrEmpty(target))
                {
                    e.FilePath = target;
                    e.Command = string.IsNullOrEmpty(args) ? $"\"{target}\"" : $"\"{target}\" {args}";
                }
            }
            else e.FilePath = file;
            ReadApproved(e);
            list.Add(e);
        }
    }

    private static void ReadApproved(StartupRaw e)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(e.ApprovedHive, RegistryView.Registry64);
            using var key = root.OpenSubKey(e.ApprovedKey!);
            if (key?.GetValue(e.ApprovedValue!) is byte[] { Length: >= 1 } data)
            {
                e.Enabled = (data[0] & 1) == 0;
                if (!e.Enabled && data.Length >= 12)
                {
                    long ft = BitConverter.ToInt64(data, 4);
                    if (ft > 0) e.DisabledAt = DateTime.FromFileTime(ft);
                }
            }
        }
        catch { }
    }

    /// <summary>Enables/disables an entry the same way Task Manager does (StartupApproved).</summary>
    public static string? SetEnabled(StartupRaw e, bool enabled)
    {
        try
        {
            if (e.Kind == StartupKind.Task)
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                svc.Connect();
                dynamic task = svc.GetFolder("\\").GetTask(e.TaskPath);
                task.Enabled = enabled;
                return null;
            }
            if (!e.CanToggle) return "Цей запис не підтримує вмикання/вимикання.";
            var data = new byte[12];
            data[0] = enabled ? (byte)2 : (byte)3;
            if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
            using var root = RegistryKey.OpenBaseKey(e.ApprovedHive, RegistryView.Registry64);
            using var key = root.CreateSubKey(e.ApprovedKey!, true);
            key.SetValue(e.ApprovedValue!, data, RegistryValueKind.Binary);
            return null;
        }
        catch (UnauthorizedAccessException) { return "Доступ заборонено. Запустіть TMan від імені адміністратора."; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Removes the entry from the registry / startup folder / task scheduler.</summary>
    public static string? Delete(StartupRaw e)
    {
        try
        {
            switch (e.Kind)
            {
                case StartupKind.Folder when e.ShortcutFile != null:
                    File.Delete(e.ShortcutFile);
                    break;
                case StartupKind.Task:
                    dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                    svc.Connect();
                    string path = e.TaskPath!;
                    int idx = path.LastIndexOf('\\');
                    dynamic folder = svc.GetFolder(idx <= 0 ? "\\" : path[..idx]);
                    folder.DeleteTask(path[(idx + 1)..], 0);
                    break;
                default:
                    using (var root = RegistryKey.OpenBaseKey(e.Hive, e.View))
                    using (var key = root.OpenSubKey(e.RegKey!, true))
                        key?.DeleteValue(e.RegValue!, false);
                    break;
            }
            if (e.ApprovedKey != null)
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(e.ApprovedHive, RegistryView.Registry64);
                    using var key = root.OpenSubKey(e.ApprovedKey, true);
                    key?.DeleteValue(e.ApprovedValue!, false);
                }
                catch { }
            }
            return null;
        }
        catch (UnauthorizedAccessException) { return "Доступ заборонено. Запустіть TMan від імені адміністратора."; }
        catch (Exception ex) { return ex.Message; }
    }

    private static (string? target, string? args) ResolveShortcut(string lnk)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic sc = shell.CreateShortcut(lnk);
            return ((string)sc.TargetPath, (string)sc.Arguments);
        }
        catch { return (null, null); }
    }

    private static void ScanTasks(List<StartupRaw> list)
    {
        var t = Type.GetTypeFromProgID("Schedule.Service");
        if (t == null) return;
        dynamic svc = Activator.CreateInstance(t)!;
        svc.Connect();
        var folders = new Stack<dynamic>();
        folders.Push(svc.GetFolder("\\"));
        while (folders.Count > 0)
        {
            dynamic folder = folders.Pop();
            try
            {
                dynamic tasks = folder.GetTasks(1); // include hidden
                int count = tasks.Count;
                for (int i = 1; i <= count; i++)
                {
                    try { AddTask(list, tasks[i]); } catch { }
                }
            }
            catch { }
            try
            {
                dynamic subs = folder.GetFolders(0);
                int count = subs.Count;
                for (int i = 1; i <= count; i++) folders.Push(subs[i]);
            }
            catch { }
        }
    }

    private static void AddTask(List<StartupRaw> list, dynamic task)
    {
        dynamic def = task.Definition;
        dynamic triggers = def.Triggers;
        int tc = triggers.Count;
        string? trig = null;
        for (int i = 1; i <= tc; i++)
        {
            int type = triggers[i].Type;
            if (type == 9) { trig = "При вході в систему"; break; }
            if (type == 8) { trig = "При завантаженні"; break; }
        }
        if (trig == null) return;

        dynamic actions = def.Actions;
        string? exe = null, args = null;
        int ac = actions.Count;
        for (int i = 1; i <= ac; i++)
        {
            dynamic a = actions[i];
            if ((int)a.Type != 0) continue; // TASK_ACTION_EXEC
            exe = a.Path;
            args = a.Arguments;
            break;
        }
        string path = task.Path;
        string? expanded = exe == null ? null : Environment.ExpandEnvironmentVariables(exe.Trim('"'));
        list.Add(new StartupRaw
        {
            Kind = StartupKind.Task,
            Name = task.Name,
            Command = exe == null ? "(дія не є запуском програми)" : $"\"{expanded}\" {args}".Trim(),
            FilePath = expanded,
            Location = "Планувальник: " + path,
            Scope = trig,
            TaskTrigger = trig,
            TaskPath = path,
            Enabled = task.Enabled,
            CanToggle = true,
            IsMicrosoft = path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase),
        });
    }

    /// <summary>Extracts the executable path from a command line.</summary>
    public static string? ExtractPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        // Unquoted path with spaces: grow token by token until a file exists.
        var parts = c.Split(' ');
        string acc = "";
        foreach (var part in parts)
        {
            acc = acc.Length == 0 ? part : acc + " " + part;
            if (File.Exists(acc)) return acc;
            if (File.Exists(acc + ".exe")) return acc + ".exe";
        }
        string first = parts[0];
        if (!first.Contains('\\'))
        {
            string sys = Path.Combine(Environment.SystemDirectory, first);
            if (File.Exists(sys)) return sys;
            if (File.Exists(sys + ".exe")) return sys + ".exe";
        }
        return first;
    }
}
