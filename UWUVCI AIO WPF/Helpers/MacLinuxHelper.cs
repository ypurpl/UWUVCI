using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using UWUVCI_AIO_WPF.Models;

namespace UWUVCI_AIO_WPF.Helpers
{
    public class MacLinuxHelper
    {
        private static readonly string[] UWUVCIHelperMessage = {
            "Don't panic! I see you're trying to run UWUCVI V3 on something that isn't Windows. Sadly, some external tool seems to not be compatible, but that's where I, ZestyTS, comes in!" +
                    "\n\nGo to the folder where UWUVCI is, you should see a folder called 'macOS' or 'linux' please go into the one meant for your system. In either folder you'll see a file called 'UWUVCI-V3-Helper' run that file." +
                    "\nDon't use Wine or any form of virtualization, that is a console app that you can run natively. Since it's a console app, make sure to run it via the terminal!" +
                    "\n\nOnce that program finishes running, it'll tell you, to click the 'OK' button on this MessageBox. The console app has it's own ReadMe, so make sure to check it out!" +
                    "\nIf it's not clear, clicking 'OK' will continue with the Inject and clicking 'Cancel' will cancel out of the inject.",
            "UWUVCI V3 Helper Program Required To Continue!" };

        [DllImport("ntdll.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void wine_get_host_version(out IntPtr sysname, out IntPtr release);

        public static void WriteFailedStepToJson(string functionName, string toolName, string arguments, string currentDirectory)
        {
            // Get the base directory where the application is running
            string basePath = AppDomain.CurrentDomain.BaseDirectory;
            string toolsJsonPath = Path.Combine(basePath, "tools.json");

            var step = new ToolStep
            {
                ToolName = toolName,
                Arguments = arguments,
                CurrentDirectory = currentDirectory,
                Function = functionName
            };

            List<ToolStep> steps;
            if (File.Exists(toolsJsonPath))
                steps = JsonConvert.DeserializeObject<List<ToolStep>>(File.ReadAllText(toolsJsonPath)) ?? new List<ToolStep>();
            else
                steps = new List<ToolStep>();

            steps.Add(step);
            File.WriteAllText(toolsJsonPath, JsonConvert.SerializeObject(steps));
        }

        public static void DisplayMessageBoxAboutTheHelper()
        {
            var result = MessageBox.Show(UWUVCIHelperMessage[0], UWUVCIHelperMessage[1], MessageBoxButton.OKCancel, MessageBoxImage.Exclamation);
            if (result != MessageBoxResult.OK)
            {
                string basePath = AppDomain.CurrentDomain.BaseDirectory;
                string toolsJsonPath = Path.Combine(basePath, "tools.json");
                if (File.Exists(toolsJsonPath))
                    File.Delete(toolsJsonPath);

                MessageBox.Show("You have requested to cancel out of the inject.", "Cancel");
                Logger.Log("User canceled Injection early");
                throw new Exception("User canceled Injection early");
            }
        }

        public static void PrepareAndInformUserOnUWUVCIHelper(string functionName, string toolName, string arguments, string realPath = "")
        {
            WriteFailedStepToJson(functionName, toolName, arguments, realPath);
            DisplayMessageBoxAboutTheHelper();
        }

        public static bool IsRunningOnLinux()
        {
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Unix)
                {
                    if (File.Exists("/System/Library/CoreServices/SystemVersion.plist"))
                        return false;
                    return true;
                }

                if (!IsRunningUnderWineOrSimilar())
                    return false;

                try
                {
                    wine_get_host_version(out IntPtr sysnamePtr, out _);
                    if (sysnamePtr != IntPtr.Zero)
                    {
                        string sysname = Marshal.PtrToStringAnsi(sysnamePtr);
                        if (!string.IsNullOrEmpty(sysname))
                        {
                            if (sysname.Equals("Linux", StringComparison.OrdinalIgnoreCase))
                                return true;
                            if (sysname.Equals("Darwin", StringComparison.OrdinalIgnoreCase))
                                return false;
                        }
                    }
                }
                catch
                {
                    // Fallback to Wine Z: root inspection when wine_get_host_version is unavailable
                }

                if (File.Exists(@"Z:\proc\version") || File.Exists(@"Z:\etc\os-release"))
                    return true;

                if (File.Exists(@"Z:\System\Library\CoreServices\SystemVersion.plist"))
                    return false;
            }
            catch (Exception ex)
            {
                Logger.Log($"Exception while checking for Linux host: {ex.Message}");
            }

            return false;
        }

        public static string ConvertWindowsPathToUnixPath(string windowsPath)
        {
            if (string.IsNullOrWhiteSpace(windowsPath))
                return windowsPath;

            if (windowsPath.StartsWith("/"))
                return windowsPath;

            string fullPath = windowsPath;
            try
            {
                if (windowsPath.Contains("\\") || (windowsPath.Length >= 2 && windowsPath[1] == ':'))
                    fullPath = Path.GetFullPath(windowsPath);
            }
            catch
            {
                fullPath = windowsPath;
            }

            try
            {
                string winepathExe = File.Exists(@"C:\windows\system32\winepath.exe")
                    ? @"C:\windows\system32\winepath.exe"
                    : "winepath";

                using var proc = new Process();
                proc.StartInfo.FileName = winepathExe;
                proc.StartInfo.Arguments = $"-u \"{fullPath}\"";
                proc.StartInfo.UseShellExecute = false;
                proc.StartInfo.CreateNoWindow = true;
                proc.StartInfo.RedirectStandardOutput = true;
                proc.StartInfo.RedirectStandardError = true;
                proc.Start();
                string output = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(5000);

                if (proc.ExitCode == 0 && !string.IsNullOrEmpty(output) && output.StartsWith("/"))
                    return output;
            }
            catch
            {
                // Fall back to deterministic drive-letter mapping below
            }

            if (fullPath.Length >= 2 && fullPath[1] == ':')
            {
                char drive = char.ToLowerInvariant(fullPath[0]);
                string remainder = fullPath.Substring(2).Replace('\\', '/');
                if (!remainder.StartsWith("/"))
                    remainder = "/" + remainder;

                if (drive == 'z')
                    return remainder;

                string winePrefix = Environment.GetEnvironmentVariable("WINEPREFIX");
                if (string.IsNullOrEmpty(winePrefix))
                {
                    string unixHome = Environment.GetEnvironmentVariable("HOME");
                    if (!string.IsNullOrEmpty(unixHome))
                        winePrefix = unixHome.TrimEnd('/') + "/.wine";
                }

                if (!string.IsNullOrEmpty(winePrefix))
                {
                    if (drive == 'c')
                        return winePrefix.TrimEnd('/') + "/drive_c" + remainder;
                    return winePrefix.TrimEnd('/') + "/dosdevices/" + drive + ":" + remainder;
                }
            }

            return fullPath.Replace('\\', '/');
        }

        private static bool LooksLikeWindowsPath(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            if (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
                return true;

            if (value.Contains("\\"))
                return true;

            return false;
        }

        public static string TranslateArgumentsForLinux(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments))
                return arguments;

            var result = new StringBuilder();
            int i = 0;
            int n = arguments.Length;

            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(arguments[i]))
                {
                    result.Append(arguments[i]);
                    i++;
                }

                if (i >= n)
                    break;

                bool inQuotes = false;
                var tokenBuilder = new StringBuilder();
                bool hadQuotes = false;

                while (i < n)
                {
                    char c = arguments[i];
                    if (c == '"')
                    {
                        inQuotes = !inQuotes;
                        hadQuotes = true;
                        i++;
                        continue;
                    }
                    if (!inQuotes && char.IsWhiteSpace(c))
                        break;

                    tokenBuilder.Append(c);
                    i++;
                }

                string token = tokenBuilder.ToString();
                string translated = token;

                if (token.StartsWith("--") && token.Contains("="))
                {
                    int eqIndex = token.IndexOf('=');
                    string flag = token.Substring(0, eqIndex + 1);
                    string val = token.Substring(eqIndex + 1);
                    if (LooksLikeWindowsPath(val))
                    {
                        string unixVal = ConvertWindowsPathToUnixPath(val);
                        translated = (hadQuotes || unixVal.Contains(" "))
                            ? $"{flag}\"{unixVal}\""
                            : $"{flag}{unixVal}";
                        result.Append(translated);
                        continue;
                    }
                }
                else if (LooksLikeWindowsPath(token))
                {
                    translated = ConvertWindowsPathToUnixPath(token);
                }

                if (hadQuotes || translated.Contains(" "))
                    result.Append('"').Append(translated.Replace("\"", "\\\"")).Append('"');
                else
                    result.Append(translated);
            }

            return result.ToString();
        }

        public static bool EnsureLinuxExecutable(string toolPath)
        {
            if (string.IsNullOrWhiteSpace(toolPath) || !File.Exists(toolPath))
                return false;

            string unixPath = ConvertWindowsPathToUnixPath(toolPath);
            string[] chmodCandidates = { @"Z:\bin\chmod", @"Z:\usr\bin\chmod", "chmod" };

            foreach (string chmodBin in chmodCandidates)
            {
                if (chmodBin.StartsWith("Z:") && !File.Exists(chmodBin))
                    continue;

                try
                {
                    using var proc = new Process();
                    proc.StartInfo.FileName = chmodBin;
                    proc.StartInfo.Arguments = $"+x \"{unixPath}\"";
                    proc.StartInfo.UseShellExecute = false;
                    proc.StartInfo.CreateNoWindow = true;
                    proc.StartInfo.RedirectStandardOutput = true;
                    proc.StartInfo.RedirectStandardError = true;
                    proc.Start();
                    proc.WaitForExit(5000);
                    if (proc.ExitCode == 0)
                        return true;
                }
                catch (Exception ex)
                {
                    Logger.Log($"chmod attempt with {chmodBin} failed: {ex.Message}");
                }
            }

            return false;
        }

        public static bool RunLinuxNativeTool(string toolPath, string arguments, string workingDirectory = null, bool debug = false)
        {
            if (!File.Exists(toolPath))
            {
                Logger.Log($"Linux native tool not found: {toolPath}");
                return false;
            }

            EnsureLinuxExecutable(toolPath);
            string translatedArgs = TranslateArgumentsForLinux(arguments);
            Logger.Log($"Running Linux native tool: {Path.GetFileName(toolPath)} {translatedArgs}");

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            using var proc = new Process();
            proc.StartInfo.FileName = toolPath;
            proc.StartInfo.Arguments = translatedArgs;
            if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                proc.StartInfo.WorkingDirectory = workingDirectory;
            proc.StartInfo.UseShellExecute = false;
            proc.StartInfo.CreateNoWindow = !debug;
            if (!debug)
                proc.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
            proc.StartInfo.RedirectStandardOutput = true;
            proc.StartInfo.RedirectStandardError = true;

            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null)
                    stdout.AppendLine(e.Data);
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null)
                    stderr.AppendLine(e.Data);
            };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            proc.WaitForExit();

            if (stdout.Length > 0)
                Logger.Log($"{Path.GetFileName(toolPath)} stdout: {stdout}");
            if (stderr.Length > 0)
                Logger.Log($"{Path.GetFileName(toolPath)} stderr: {stderr}");

            if (proc.ExitCode != 0)
            {
                Logger.Log($"{Path.GetFileName(toolPath)} exited with code {proc.ExitCode}");
                return false;
            }

            return true;
        }

        public static bool IsRunningUnderWineOrSimilar()
        {
            try
            {
                // Check for Wine
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Wine"))
                {
                    if (key != null)
                        return true;
                }

                string winePrefix = Environment.GetEnvironmentVariable("WINEPREFIX");
                if (!string.IsNullOrEmpty(winePrefix))
                    return true;

                // Check for Proton
                string protonPrefix = Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH");
                if (!string.IsNullOrEmpty(protonPrefix))
                    return true;

                // Check for CrossOver
                string crossoverPrefix = Environment.GetEnvironmentVariable("CROSSOVER_PREFIX");
                if (!string.IsNullOrEmpty(crossoverPrefix))
                    return true;

                // Check for BoxedWine
                string boxedWinePrefix = Environment.GetEnvironmentVariable("BOXEDWINE_PATH");
                if (!string.IsNullOrEmpty(boxedWinePrefix))
                    return true;

                // Check for PlayOnLinux
                string polPrefix = Environment.GetEnvironmentVariable("PLAYONLINUX");
                if (!string.IsNullOrEmpty(polPrefix))
                    return true;

                // Check for Lutris
                string lutrisEnv = Environment.GetEnvironmentVariable("LUTRIS_GAME_UUID");
                if (!string.IsNullOrEmpty(lutrisEnv))
                    return true;

                // Check for Bottles
                string bottlesEnv = Environment.GetEnvironmentVariable("BOTTLES_WINEPREFIX");
                if (!string.IsNullOrEmpty(bottlesEnv))
                    return true;

                // Check for Winetricks
                string winetricksEnv = Environment.GetEnvironmentVariable("WINETRICKS");
                if (!string.IsNullOrEmpty(winetricksEnv))
                    return true;

                // Check for Cedega (WineX)
                string cedegaEnv = Environment.GetEnvironmentVariable("CEDEGA");
                if (!string.IsNullOrEmpty(cedegaEnv))
                    return true;

                // Check for common Wine/Proton files
                if (File.Exists("/usr/bin/wine") || File.Exists("/usr/local/bin/wine") || File.Exists("/usr/bin/proton"))
                    return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception while checking for Wine or similar: {ex.Message}");
            }

            return false;
        }

        public static bool IsRunningInVirtualMachine()
        {
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT * FROM Win32_BIOS"))
                    foreach (var _ in from ManagementObject bios in searcher.Get()
                                      let manufacturer = bios["Manufacturer"]?.ToString() ?? string.Empty
                                      where manufacturer.Contains("VMware") || manufacturer.Contains("VirtualBox") || manufacturer.Contains("Parallels") || manufacturer.Contains("Xen") || manufacturer.Contains("KVM") || manufacturer.Contains("Bhyve")
                                      select new { })
                        return true;

                string[] virtualizationIndicators = { "Parallels", "VMware", "VirtualBox", "QEMU", "Hyper-V", "Xen", "KVM", "Bhyve", "Bochs", "OpenStack", "ProxMox", "Virtuozzo" };
                foreach (string indicator in virtualizationIndicators)
                    if (Environment.OSVersion.VersionString.Contains(indicator))
                        return true;

                // Check for common VM files
                string[] vmFiles = { "/usr/bin/vmware", "/usr/bin/virtualbox", "/usr/bin/qemu", "/usr/bin/kvm", "/usr/bin/hyperv" };
                if (vmFiles.Any(File.Exists))
                    return true;

                // Check for Docker
                string dockerEnv = Environment.GetEnvironmentVariable("DOCKER_ENV");
                if (!string.IsNullOrEmpty(dockerEnv) || File.Exists("/.dockerenv"))
                    return true;

                // Check for common VM processes
                string[] vmProcesses = { "vmware", "virtualbox", "qemu", "kvm", "hyperv" };
                foreach (var processName in vmProcesses)
                    if (Process.GetProcessesByName(processName).Length > 0)
                        return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception while checking for virtual machine: {ex.Message}");
            }

            return false;
        }
    }
}
