// TMan-<version>-setup.exe: installs, updates or removes TMan on a computer without the SDK, .NET 11 or pwsh.
// Built by tools\release.ps1 with the C# 5 compiler of .NET Framework 4.8, which every Windows 10/11 has; so C# 5 only.
//
// The window runs with the user's own rights. "Install" starts this exe again elevated ("/apply"): that process
// unpacks the embedded payload.zip into a folder only administrators can write to and runs install.ps1 -Elevated
// from it. All the installation logic is in that script.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("TMan — встановлення")]
[assembly: AssemblyProduct("TMan")]

internal static class Setup
{
    private static readonly string Dest = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TMan");
    private const string ArpKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TMan"; // must match install.ps1
    private static readonly string Version = Application.ProductVersion;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 2 && args[0] == "/extract") // unpack without installing
        {
            Extract(Directory.CreateDirectory(args[1]).FullName);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "/apply") return Apply(args[1], args.Skip(2).ToArray());
        Application.Run(new SetupForm());
        return 0;
    }

    // ───────── elevated half ─────────

    private static int Apply(string userSid, string[] options)
    {
        string dir = null;
        string error;
        try
        {
            dir = CreateAdminFolder();
            Extract(dir);
            string script = Path.Combine(dir, "install.ps1");
            var psi = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" -Elevated -Quiet -UserSid " +
                new SecurityIdentifier(userSid).Value + " -Dest \"" + Dest + "\" -Stage \"" + Path.Combine(dir, "app") + "\"" +
                string.Concat(options.Where(o => o == "-Uninstall" || o == "-NoElevatedTask" || o == "-NoBackground")
                                     .Select(o => " " + o)))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables.Remove("PSModulePath"); // inherited from pwsh it would point at PowerShell 7 modules
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode == 0) return 0;
                error = (output + "\n" + err.Result).Trim();
            }
        }
        catch (Exception e) { error = e.Message; }
        finally
        {
            try { if (dir != null) Directory.Delete(dir, true); } catch (Exception) { } // leftovers in Windows\Temp
        }
        MessageBox.Show(error, "TMan — помилка", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 1;
    }

    /// <summary>The script in it runs elevated, so nobody else may be able to replace it.</summary>
    private static string CreateAdminFolder()
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return Directory.CreateDirectory(Path.Combine(windows, "Temp", "TMan-setup-" + Guid.NewGuid().ToString("N")), acl).FullName;
    }

    private static void Extract(string dir)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            zip.ExtractToDirectory(dir);
    }

    // ───────── window ─────────

    private sealed class SetupForm : Form
    {
        private readonly CheckBox _admin, _background;
        private readonly Button _install, _uninstall;
        private readonly Label _status;
        private readonly ProgressBar _progress;

        public SetupForm()
        {
            string installed = InstalledVersion();
            bool exists = installed != null;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.75f);
            Text = "TMan " + Version;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(500, 288);

            Controls.Add(new Label { Text = "TMan — диспетчер завдань", Font = new Font("Segoe UI Semibold", 15f), Location = new Point(20, 16), Size = new Size(460, 34) });
            Controls.Add(new Label
            {
                Text = (exists ? "Встановлена версія: " + installed + ". Нова версія: " + Version + ".\n" : "Версія " + Version + ".\n") +
                       "Папка: " + Dest + ". Ctrl+Shift+Esc відкриватиме TMan замість стандартного диспетчера.",
                Location = new Point(22, 54), Size = new Size(456, 62)
            });
            _admin = new CheckBox { Text = "Відкривати з правами адміністратора без запиту UAC", Location = new Point(24, 122), Size = new Size(456, 26), Checked = !exists || TaskExists("TMan elevated") };
            _background = new CheckBox { Text = "Тримати у фоні: вікно відкривається миттєво", Location = new Point(24, 150), Size = new Size(456, 26), Checked = !exists || File.Exists(Path.Combine(Dest, "TMan.background")) };
            _status = new Label { Location = new Point(22, 186), Size = new Size(456, 24), Text = exists ? "Відкритий TMan буде закрито." : "" };
            _progress = new ProgressBar { Location = new Point(24, 212), Size = new Size(452, 6), Style = ProgressBarStyle.Marquee, Visible = false };
            _install = new Button { Text = exists ? "Оновити" : "Встановити", Location = new Point(356, 236), Size = new Size(120, 34) };
            _uninstall = new Button { Text = "Видалити", Location = new Point(24, 236), Size = new Size(120, 34), Visible = exists };
            _install.Click += async (s, e) => await RunAsync(
                (_admin.Checked ? "" : " -NoElevatedTask") + (_background.Checked ? "" : " -NoBackground"),
                "Встановлюю…", "Готово. Натисни Ctrl+Shift+Esc.");
            _uninstall.Click += async (s, e) =>
            {
                if (MessageBox.Show(this, "Видалити TMan і повернути стандартний диспетчер завдань?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    await RunAsync(" -Uninstall", "Видаляю…", "TMan видалено. Стандартний диспетчер повернуто.");
            };
            Controls.AddRange(new Control[] { _admin, _background, _status, _progress, _install, _uninstall });
            AcceptButton = _install;
            ResumeLayout(false);
        }

        private async Task RunAsync(string options, string busy, string done)
        {
            SetBusy(true, busy);
            int code = -1;
            try
            {
                // The task must run as this user, even if UAC elevates under another administrator account.
                var psi = new ProcessStartInfo(Application.ExecutablePath, "/apply " + WindowsIdentity.GetCurrent().User.Value + options)
                    { UseShellExecute = true, Verb = "runas" };
                code = await Task.Run(() => { using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; } });
            }
            catch (Win32Exception) { } // UAC prompt declined
            if (code != 0)
            {
                SetBusy(false, code < 0 ? "Скасовано: без прав адміністратора встановити не можна." : "Не вдалося.");
                return;
            }
            SetBusy(false, done);
            _admin.Enabled = _background.Enabled = _uninstall.Visible = false;
            var close = new Button { Text = "Закрити", Location = _install.Location, Size = _install.Size };
            close.Click += (s, e) => Close();
            Controls.Remove(_install);
            Controls.Add(close);
            AcceptButton = close;
            close.Focus();
        }

        private void SetBusy(bool busy, string status)
        {
            _status.Text = status;
            _progress.Visible = busy;
            ControlBox = !busy;
            _admin.Enabled = _background.Enabled = _install.Enabled = _uninstall.Enabled = !busy;
        }

        private static string InstalledVersion()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(ArpKey))
            {
                var v = key == null ? null : key.GetValue("DisplayVersion") as string;
                if (v != null) return v;
            }
            string exe = Path.Combine(Dest, "TMan.exe"); // installed by an older install.ps1
            return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion.Split('+')[0] : null;
        }

        private static bool TaskExists(string name)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/query /tn \"\\" + name + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch (Win32Exception) { return true; }
        }
    }
}
