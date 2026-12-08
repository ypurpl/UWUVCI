using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using UWUVCI_AIO_WPF.Helpers;

namespace UWUVCI_AIO_WPF.Classes
{
    class ToolCheck
    {
        static string FolderName = "bin\\Tools";
        public static string backupulr = @"https://github.com/Hotbrawl20/UWUVCI-Tools/raw/master/";
        public const string NicoLinuxToolsUrl = @"https://github.com/NicoAICP/UWUVCI-Tools/raw/cd578d6e99f8ec5bbed2191767921792eba09854/";

        private static readonly Dictionary<string, string> LinuxToolMd5Fallbacks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "wit-linux", "6af25e230673f0d75d6f99924597d710" },
            { "wstrt-linux", "13f77ab7853695b9dfd11272562d7086" }
        };

        public static string[] ToolNames =
        {
            "N64Converter.exe",
            "png2tga.exe",
            "psb.exe",
            "RetroInject.exe",
            "tga_verify.exe",
            "wiiurpxtool.exe",
            "INICreator.exe",
            "blank.ini",
            "FreeImage.dll",
            "BuildPcePkg.exe",
            "BuildTurboCdPcePkg.exe",
            "goomba.gba",
            "nfs2iso2nfs.exe",
            "nintendont.dol",
            "nintendont_force.dol",
            "GetExtTypePatcher.exe",
            "wit.exe",
            "wstrt.exe",
            "cygwin1.dll",
            "cygz.dll",
            "cyggcc_s-1.dll",
            "NintendontConfig.exe",
            "BASE.zip",
            "tga2png.exe",
            "iconTex.tga",
            "wii-vmc.exe",
            "bootTvTex.png",
            "ConvertToISO.exe",
            "NKit.dll",
            "SharpCompress.dll",
            "NKit.dll.config",
            "sox.exe",
            "jpg2tga.exe",
            "bmp2tga.exe",
            "ConvertToNKit.exe",
            "wglp.exe",
            "font.otf",
            "ChangeAspectRatio.exe",
            "font2.ttf",
            "forwarder.dol",
            "gba1.zip",
            "gba2.zip",
            "c2w_patcher.exe",
            "DSLayoutScreens.zip",
            "cygcrypto-1.1.dll",
            "cygncursesw-10.dll"
        };

        static ToolCheck()
        {
            if (MacLinuxHelper.IsRunningOnLinux())
            {
                var tools = ToolNames.ToList();
                if (!tools.Contains("wit-linux"))
                    tools.Add("wit-linux");
                if (!tools.Contains("wstrt-linux"))
                    tools.Add("wstrt-linux");
                ToolNames = tools.ToArray();
            }
        }

        public static bool IsLinuxNativeTool(string name)
        {
            string fileName = Path.GetFileName(name);
            return fileName == "wit-linux" || fileName == "wstrt-linux";
        }

        public static string GetToolDownloadUrl(string name)
        {
            string fileName = Path.GetFileName(name);
            return IsLinuxNativeTool(fileName) ? NicoLinuxToolsUrl + fileName : backupulr + name;
        }

        public static string GetToolMd5Url(string name)
        {
            return GetToolDownloadUrl(name) + ".md5";
        }

        public static bool DoesToolsFolderExist()
        {
            try
            {
                return Directory.Exists(FolderName);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsToolRight(string name)
        {
            bool ret = false;
            var md5 = "";
            string md5File = name + ".md5";
            try
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                catch { }

                using (WebClient client = new WebClient())
                {
                    client.DownloadFile(GetToolMd5Url(name), md5File);
                }

                using (StreamReader sr = new StreamReader(md5File))
                {
                    md5 = sr.ReadLine()?.Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error downloading MD5 file for {name}: {ex.Message}");
                if (!LinuxToolMd5Fallbacks.TryGetValue(Path.GetFileName(name), out md5))
                    return false;  // Early return if MD5 file cannot be downloaded
            }
            finally
            {
                if (File.Exists(md5File))
                {
                    try { File.Delete(md5File); } catch { }
                }
            }

            if (!File.Exists(name) || string.IsNullOrEmpty(md5))
                return false;

            ret = string.Equals(CalculateMD5(name), md5, StringComparison.OrdinalIgnoreCase);

            return ret;
        }


        public static string CalculateMD5(string filename)
        {
            using var md5 = MD5.Create();
            using var stream = File.OpenRead(filename);
            string ret = BitConverter.ToString(md5.ComputeHash(stream)).Replace("-", "").ToLower();
            stream.Close();
            return ret;
        }

        public static List<MissingTool> CheckForMissingTools()
        {
            List<MissingTool> missingTools = new List<MissingTool>();

            foreach (string toolName in ToolNames)
            {
                string path = Path.Combine(FolderName, toolName);

                // Check if the tool exists and has the right MD5 hash
                if (!DoesToolExist(path))
                    missingTools.Add(new MissingTool(toolName, path));
            }

            return missingTools;
        }


        private static bool DoesToolExist(string path, int retryCount = 0)
        {
            const int MaxRetries = 3;  // Define a maximum number of retries

            if (!File.Exists(path))
                return false;

            if (IsLinuxNativeTool(path) && MacLinuxHelper.IsRunningOnLinux())
                MacLinuxHelper.EnsureLinuxExecutable(path);

            if (path.ToLower().Contains("gba1.zip") || path.ToLower().Contains("gba2.zip"))
            {
                if (!File.Exists(Path.Combine(FolderName, "MArchiveBatchTool.exe")) || !File.Exists(Path.Combine(FolderName, "ucrtbase.dll")))
                {
                    try
                    {
                        ZipFile.ExtractToDirectory(path, FolderName);
                    }
                    catch (Exception)
                    {
                        if (retryCount < MaxRetries)
                        {
                            Thread.Sleep(200);
                            return DoesToolExist(path, retryCount + 1);  // Recursively retry
                        }
                        else
                        {
                            Console.WriteLine($"Failed to extract {path} after {MaxRetries} attempts.");
                            return false;
                        }
                    }
                }
            }
            return true;
        }

    }

    public class MissingTool
    {
        public string Name { get; set; }
        public string Path { get; set; }

        public MissingTool(string n, string p)
        {
            Name = n;
            FileInfo f = new FileInfo(p);
            Path = f.FullName;
        }
    }
}
