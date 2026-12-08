using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr wine_get_unix_file_name(string dosPath);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetProcessHeap();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool HeapFree(IntPtr hHeap, uint dwFlags, IntPtr lpMem);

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

        private static string ReadNullTerminatedUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return null;

            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0)
                len++;

            if (len == 0)
                return string.Empty;

            byte[] bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }

        private static string TryConvertExistingViaWineKernel(string dosPath)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                ptr = wine_get_unix_file_name(dosPath);
                if (ptr == IntPtr.Zero)
                    return null;

                string result = ReadNullTerminatedUtf8(ptr);
                return !string.IsNullOrEmpty(result) && result.StartsWith("/") ? result : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (ptr != IntPtr.Zero)
                {
                    try { HeapFree(GetProcessHeap(), 0, ptr); }
                    catch { }
                }
            }
        }

        private static string TryConvertViaWineKernel(string fullPath)
        {
            try
            {
                if (File.Exists(fullPath) || Directory.Exists(fullPath))
                {
                    string direct = TryConvertExistingViaWineKernel(fullPath);
                    if (!string.IsNullOrEmpty(direct))
                        return direct;
                }

                var pendingSegments = new Stack<string>();
                string current = fullPath.TrimEnd('\\', '/');
                while (!string.IsNullOrEmpty(current))
                {
                    if (Directory.Exists(current) || File.Exists(current))
                    {
                        string baseUnix = TryConvertExistingViaWineKernel(current);
                        if (!string.IsNullOrEmpty(baseUnix))
                        {
                            string combined = baseUnix.TrimEnd('/');
                            while (pendingSegments.Count > 0)
                            {
                                string seg = pendingSegments.Pop();
                                if (!string.IsNullOrEmpty(seg))
                                    combined = (combined.Length == 0 ? "" : combined) + "/" + seg;
                            }
                            return string.IsNullOrEmpty(combined) ? "/" : combined;
                        }
                        break;
                    }

                    string parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                        break;

                    string leaf = Path.GetFileName(current);
                    if (!string.IsNullOrEmpty(leaf))
                        pendingSegments.Push(leaf);

                    current = parent;
                }
            }
            catch
            {
                // Fall through to winepath / deterministic drive mapping
            }

            return null;
        }

        public static string LastLinuxToolError { get; private set; }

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

            string kernelMapped = TryConvertViaWineKernel(fullPath);
            if (!string.IsNullOrEmpty(kernelMapped) && kernelMapped.StartsWith("/"))
                return kernelMapped;

            try
            {
                string winepathExe = File.Exists(@"C:\windows\system32\winepath.exe")
                    ? @"C:\windows\system32\winepath.exe"
                    : (File.Exists(@"C:\windows\syswow64\winepath.exe") ? @"C:\windows\syswow64\winepath.exe" : null);

                if (!string.IsNullOrEmpty(winepathExe))
                {
                    using var proc = new Process();
                    proc.StartInfo.FileName = winepathExe;
                    proc.StartInfo.Arguments = $"-u \"{fullPath}\"";
                    proc.StartInfo.UseShellExecute = false;
                    proc.StartInfo.CreateNoWindow = true;
                    proc.StartInfo.RedirectStandardOutput = true;
                    proc.StartInfo.RedirectStandardError = true;
                    if (proc.Start())
                    {
                        string output = proc.StandardOutput.ReadToEnd().Trim();
                        proc.WaitForExit(5000);
                        if (proc.HasExited && proc.ExitCode == 0 && !string.IsNullOrEmpty(output) && output.StartsWith("/"))
                            return output;
                    }
                }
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

        private static List<string> TokenizeAndTranslateArguments(string arguments)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(arguments))
                return tokens;

            int i = 0;
            int n = arguments.Length;

            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(arguments[i]))
                    i++;

                if (i >= n)
                    break;

                bool inQuotes = false;
                var tokenBuilder = new StringBuilder();

                while (i < n)
                {
                    char c = arguments[i];
                    if (c == '"')
                    {
                        inQuotes = !inQuotes;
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
                        translated = flag + ConvertWindowsPathToUnixPath(val);
                }
                else if (LooksLikeWindowsPath(token))
                {
                    translated = ConvertWindowsPathToUnixPath(token);
                }

                tokens.Add(translated);
            }

            return tokens;
        }

        public static string TranslateArgumentsForLinux(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments))
                return arguments;

            List<string> tokens = TokenizeAndTranslateArguments(arguments);
            var result = new StringBuilder();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (i > 0)
                    result.Append(' ');

                string token = tokens[i];
                if (token.Contains(" ") || token.Contains("\t") || token.Contains("\""))
                {
                    if (token.StartsWith("--") && token.Contains("="))
                    {
                        int eqIndex = token.IndexOf('=');
                        string flag = token.Substring(0, eqIndex + 1);
                        string val = token.Substring(eqIndex + 1);
                        result.Append(flag).Append('"').Append(val.Replace("\"", "\\\"")).Append('"');
                    }
                    else
                    {
                        result.Append('"').Append(token.Replace("\"", "\\\"")).Append('"');
                    }
                }
                else
                {
                    result.Append(token);
                }
            }

            return result.ToString();
        }

        private static string EscapePosixSingleQuote(string value)
        {
            if (value == null)
                return "''";
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        private static bool RunViaPosixShell(string scriptBody, out string stdout, out string stderr, out int exitCode, int timeoutMs = -1)
        {
            stdout = string.Empty;
            stderr = string.Empty;
            exitCode = -1;

            string runDirWin = null;
            string runDirUnix = null;

            try
            {
                string candidateWin = Path.Combine(Path.GetTempPath(), "uwuvci_linux_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(candidateWin);
                string candidateUnix = ConvertWindowsPathToUnixPath(candidateWin);

                if (!string.IsNullOrEmpty(candidateUnix) && candidateUnix.StartsWith("/"))
                {
                    runDirWin = candidateWin;
                    runDirUnix = candidateUnix.TrimEnd('/');
                }
                else
                {
                    try { Directory.Delete(candidateWin, true); } catch { }
                    if (Directory.Exists(@"Z:\tmp"))
                    {
                        string id = "uwuvci_linux_" + Guid.NewGuid().ToString("N");
                        runDirWin = Path.Combine(@"Z:\tmp", id);
                        Directory.CreateDirectory(runDirWin);
                        runDirUnix = "/tmp/" + id;
                    }
                }

                if (string.IsNullOrEmpty(runDirWin) || string.IsNullOrEmpty(runDirUnix))
                {
                    stderr = "Unable to resolve a temporary POSIX working directory for Wine/Linux execution.";
                    return false;
                }

                string runShWin = Path.Combine(runDirWin, "run.sh");
                string stdoutWin = Path.Combine(runDirWin, "stdout.log");
                string stderrWin = Path.Combine(runDirWin, "stderr.log");
                string doneTmpWin = Path.Combine(runDirWin, "done.tmp");
                string doneWin = Path.Combine(runDirWin, "done.txt");

                string runShUnix = runDirUnix + "/run.sh";
                string stdoutUnix = runDirUnix + "/stdout.log";
                string stderrUnix = runDirUnix + "/stderr.log";
                string doneTmpUnix = runDirUnix + "/done.tmp";
                string doneUnix = runDirUnix + "/done.txt";

                var sb = new StringBuilder();
                sb.Append("#!/bin/sh\n");
                sb.Append("exec </dev/null >").Append(EscapePosixSingleQuote(stdoutUnix))
                  .Append(" 2>").Append(EscapePosixSingleQuote(stderrUnix)).Append("\n");
                sb.Append("__uwuvci_done_tmp=").Append(EscapePosixSingleQuote(doneTmpUnix)).Append("\n");
                sb.Append("__uwuvci_done_final=").Append(EscapePosixSingleQuote(doneUnix)).Append("\n");
                sb.Append("__uwuvci_rc=1\n");
                sb.Append("trap 'printf \"%d\\n\" \"$__uwuvci_rc\" >\"$__uwuvci_done_tmp\" && mv -f \"$__uwuvci_done_tmp\" \"$__uwuvci_done_final\"' EXIT\n");
                sb.Append(scriptBody.Replace("\r\n", "\n")).Append("\n");
                sb.Append("__uwuvci_rc=$?\n");
                sb.Append("exit \"$__uwuvci_rc\"\n");

                File.WriteAllText(runShWin, sb.ToString(), new UTF8Encoding(false));

                string[] shCandidates = { @"Z:\bin\sh", @"Z:\usr\bin\sh", @"Z:\bin\bash", @"Z:\usr\bin\bash", "sh" };
                bool launched = false;
                Exception lastStartEx = null;

                foreach (string shBin in shCandidates)
                {
                    if (shBin.StartsWith("Z:") && !File.Exists(shBin))
                        continue;

                    try
                    {
                        using var proc = new Process();
                        proc.StartInfo.FileName = shBin;
                        proc.StartInfo.Arguments = "\"" + runShUnix.Replace("\"", "\\\"") + "\"";
                        proc.StartInfo.UseShellExecute = false;
                        proc.StartInfo.CreateNoWindow = true;
                        proc.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;

                        // Note: under Wine, NtCreateUserProcess returns a NULL handle for native ELF
                        // binaries (fork_and_exec), so proc.Start() returns false even when /bin/sh
                        // started cleanly. Never call WaitForExit/ExitCode unless Start() returned true.
                        bool hasHandle = proc.Start();
                        launched = true;

                        if (hasHandle)
                        {
                            try
                            {
                                if (timeoutMs > 0)
                                    proc.WaitForExit(timeoutMs);
                                else
                                    proc.WaitForExit();
                            }
                            catch (InvalidOperationException)
                            {
                                // Fall through to done.txt polling
                            }
                        }

                        var sw = Stopwatch.StartNew();
                        while (!File.Exists(doneWin))
                        {
                            if (timeoutMs > 0 && sw.ElapsedMilliseconds >= timeoutMs)
                            {
                                stderr = $"Timed out waiting for Linux command after {timeoutMs} ms.";
                                return false;
                            }
                            Thread.Sleep(50);
                        }

                        break;
                    }
                    catch (Win32Exception ex)
                    {
                        lastStartEx = ex;
                    }
                }

                if (!launched)
                {
                    stderr = lastStartEx != null
                        ? $"Failed to launch POSIX shell: {lastStartEx.Message}"
                        : "Unable to locate /bin/sh to execute native Linux binary.";
                    return false;
                }

                if (File.Exists(stdoutWin))
                    stdout = File.ReadAllText(stdoutWin, Encoding.UTF8);
                if (File.Exists(stderrWin))
                    stderr = File.ReadAllText(stderrWin, Encoding.UTF8);

                if (File.Exists(doneWin))
                {
                    string rcText = File.ReadAllText(doneWin, Encoding.UTF8).Trim();
                    if (!int.TryParse(rcText, out exitCode))
                        exitCode = 1;
                }

                return exitCode == 0;
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(runDirWin) && Directory.Exists(runDirWin))
                {
                    try { Directory.Delete(runDirWin, true); }
                    catch { }
                }
            }
        }

        public static bool EnsureLinuxExecutable(string toolPath)
        {
            if (string.IsNullOrWhiteSpace(toolPath) || !File.Exists(toolPath))
                return false;

            string unixPath = ConvertWindowsPathToUnixPath(toolPath);
            string quotedPath = EscapePosixSingleQuote(unixPath);
            string script = $"test -x {quotedPath} || chmod +x {quotedPath}";

            if (RunViaPosixShell(script, out _, out string stderr, out int exitCode, 10000))
                return exitCode == 0;

            if (!string.IsNullOrWhiteSpace(stderr))
                Logger.Log($"EnsureLinuxExecutable failed for {toolPath}: {stderr}");

            return false;
        }

        public static bool RunLinuxNativeTool(string toolPath, string arguments, string workingDirectory = null, bool debug = false)
        {
            LastLinuxToolError = null;
            if (!File.Exists(toolPath))
            {
                LastLinuxToolError = $"Tool not found: {toolPath}";
                Logger.Log($"Linux native tool not found: {toolPath}");
                return false;
            }

            string toolUnix = ConvertWindowsPathToUnixPath(toolPath);
            List<string> tokens = TokenizeAndTranslateArguments(arguments);

            Logger.Log($"Running Linux native tool: {Path.GetFileName(toolPath)} {TranslateArgumentsForLinux(arguments)}");

            if (Environment.OSVersion.Platform == PlatformID.Unix && !IsRunningUnderWineOrSimilar())
            {
                EnsureLinuxExecutable(toolPath);
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();

                using var proc = new Process();
                proc.StartInfo.FileName = toolUnix;
                proc.StartInfo.Arguments = TranslateArgumentsForLinux(arguments);
                if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                    proc.StartInfo.WorkingDirectory = ConvertWindowsPathToUnixPath(workingDirectory);
                proc.StartInfo.UseShellExecute = false;
                proc.StartInfo.CreateNoWindow = !debug;
                proc.StartInfo.RedirectStandardOutput = true;
                proc.StartInfo.RedirectStandardError = true;
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

                if (!proc.Start())
                    return false;

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                proc.WaitForExit();

                if (stdout.Length > 0)
                    Logger.Log($"{Path.GetFileName(toolPath)} stdout: {stdout}");
                if (stderr.Length > 0)
                    Logger.Log($"{Path.GetFileName(toolPath)} stderr: {stderr}");

                return proc.ExitCode == 0;
            }

            var cmdBuilder = new StringBuilder();
            cmdBuilder.Append("chmod +x ").Append(EscapePosixSingleQuote(toolUnix)).Append(" 2>/dev/null || true\n");

            if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
            {
                string workDirUnix = ConvertWindowsPathToUnixPath(workingDirectory);
                cmdBuilder.Append("cd ").Append(EscapePosixSingleQuote(workDirUnix)).Append(" || exit 127\n");
            }

            cmdBuilder.Append(EscapePosixSingleQuote(toolUnix));
            foreach (string token in tokens)
                cmdBuilder.Append(' ').Append(EscapePosixSingleQuote(token));

            bool ok = RunViaPosixShell(cmdBuilder.ToString(), out string shellStdout, out string shellStderr, out int shellExitCode);

            if (!string.IsNullOrEmpty(shellStdout))
                Logger.Log($"{Path.GetFileName(toolPath)} stdout: {shellStdout}");
            if (!string.IsNullOrEmpty(shellStderr))
                Logger.Log($"{Path.GetFileName(toolPath)} stderr: {shellStderr}");

            if (!ok)
            {
                string detail = !string.IsNullOrWhiteSpace(shellStderr) ? shellStderr.Trim() : shellStdout.Trim();
                if (detail.Length > 400)
                    detail = detail.Substring(0, 400) + "...";
                LastLinuxToolError = $"Exit code {shellExitCode}" + (string.IsNullOrEmpty(detail) ? string.Empty : $": {detail}");
                Logger.Log($"{Path.GetFileName(toolPath)} failed ({LastLinuxToolError})");
            }

            return ok;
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
