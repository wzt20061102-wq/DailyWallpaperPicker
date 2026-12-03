// Copyright (C) 2026 wzt20061102-wq
// Licensed under GNU GPL v3 only, with the additional Steamworks linking
// permission in LICENSE.STEAMWORKS-EXCEPTION. See LICENSE for full terms.
using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    internal static class DefenderWallpaperScanner
    {
        const int ScanTimeoutSeconds = 180;

        internal static async Task ScanAsync(string directory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.GetFullPath(directory);
            if (!Directory.Exists(target) || new DirectoryInfo(target).Parent == null)
                throw new IOException("找不到需要查毒的壁纸目录。");
            CacheStore.NoLinkedAncestors(target);
            target = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            RunResult result;
            try
            {
                string scanner = FindScanner();
                // Custom scan only. Disabling remediation also ignores Defender exclusions and
                // scans archives. With remediation disabled, exit 0 cannot mean threats were fixed.
                string arguments = "-Scan -ScanType 3 -File " + Processes.Quote(target) + " -DisableRemediation";
                result = await Processes.Run(scanner, arguments, Path.GetDirectoryName(scanner),
                    ScanTimeoutSeconds, token).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new IOException("Microsoft Defender 查毒超时，壁纸未通过安全检查。", ex);
            }
            catch (Win32Exception ex)
            {
                throw new IOException("无法启动 Microsoft Defender 查毒，壁纸未通过安全检查。", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException("无法访问 Microsoft Defender 查毒工具，壁纸未通过安全检查。", ex);
            }

            if (result.ExitCode == 2)
                throw new IOException("Microsoft Defender 报告存在威胁或扫描失败，已拦截此壁纸。");
            if (result.ExitCode != 0)
                throw new IOException("Microsoft Defender 未完成查毒（代码 0x" + result.ExitCode.ToString("X8") + "），已拦截此壁纸。");
        }

        static string FindScanner()
        {
            string commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!String.IsNullOrEmpty(commonData))
            {
                string platform = Path.Combine(commonData, "Microsoft", "Windows Defender", "Platform");
                string latest = null;
                Version latestVersion = null;
                if (Directory.Exists(platform))
                {
                    CacheStore.NoLinkedAncestors(platform);
                    foreach (string folder in Directory.GetDirectories(platform))
                    {
                        Version version;
                        if (!Version.TryParse(Path.GetFileName(folder).Split('-')[0], out version)) continue;
                        string candidate = ExistingScanner(folder);
                        if (candidate != null && (latestVersion == null || version > latestVersion ||
                            (version == latestVersion && StringComparer.OrdinalIgnoreCase.Compare(candidate, latest) > 0)))
                        {
                            latestVersion = version;
                            latest = candidate;
                        }
                    }
                }
                if (latest != null) return latest;
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!String.IsNullOrEmpty(programFiles))
            {
                string scanner = ExistingScanner(Path.Combine(programFiles, "Windows Defender"));
                if (scanner != null) return scanner;
            }
            throw new IOException("未找到 Microsoft Defender 查毒工具，已拦截此壁纸。");
        }

        static string ExistingScanner(string folder)
        {
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                return null;
            string path = Path.Combine(folder, "MpCmdRun.exe");
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 ? path : null;
        }
    }
}
