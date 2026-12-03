// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    internal sealed class WallpaperSafetyException : IOException
    {
        internal WallpaperSafetyException(string message) : base(message) { }
        internal WallpaperSafetyException(string message, Exception inner) : base(message, inner) { }
    }

    internal sealed class WallpaperSafety
    {
        static readonly HashSet<string> UnsafeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".com", ".scr", ".cpl", ".ocx", ".sys", ".drv", ".msi", ".msp",
            ".appx", ".msix", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
            ".wsf", ".wsh", ".hta", ".lnk", ".url", ".pif", ".reg", ".chm",
            ".zip", ".7z", ".rar", ".iso", ".cab", ".tar", ".gz"
        };

        static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".m4v", ".mpeg", ".mpg"
        };

        readonly Func<string, CancellationToken, Task> scan;
        // The controller holds its cache gate while accessing these process-local results.
        readonly Dictionary<string, string> scanned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal WallpaperSafety(Func<string, CancellationToken, Task> scan)
        {
            this.scan = scan;
        }

        internal async Task ScanAsync(string directory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string before = HoverPreviewVerifier.Fingerprint(directory);
                await ScanUnchangedAsync(directory, before, token).ConfigureAwait(false);
            }
            catch (WallpaperSafetyException) { throw; }
            catch (IOException ex)
            {
                throw new WallpaperSafetyException("无法完成壁纸文件的安全检查。", ex);
            }
        }

        internal async Task<string> VerifyCacheAsync(string directory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string before = HoverPreviewVerifier.Fingerprint(directory);
            string project = CacheStore.Verify(directory);
            string known;
            if (!scanned.TryGetValue(directory, out known) || before != known)
            {
                await ScanUnchangedAsync(directory, before, token).ConfigureAwait(false);
                if (scanned.Count >= 32) scanned.Clear();
                scanned[directory] = before;
            }
            else RequireUnchanged(directory, before);
            return project;
        }

        async Task ScanUnchangedAsync(string directory, string before, CancellationToken token)
        {
            CheckContent(directory, token);
            try { await scan(directory, token).ConfigureAwait(false); }
            catch (WallpaperSafetyException) { throw; }
            catch (IOException ex)
            {
                throw new WallpaperSafetyException(ex.Message, ex);
            }
            token.ThrowIfCancellationRequested();
            RequireUnchanged(directory, before);
        }

        static void RequireUnchanged(string directory, string before)
        {
            if (before != HoverPreviewVerifier.Fingerprint(directory))
                throw new WallpaperSafetyException("扫描期间壁纸文件发生变化，已拦截。");
        }

        static void CheckContent(string directory, CancellationToken token)
        {
            string project = CacheStore.CheckProject(directory);
            var document = Json.Read<Dictionary<string, object>>(project);
            string file = (string)document["file"];
            string extension = Path.GetExtension(file);
            bool video = String.Equals((string)document["type"], "video", StringComparison.OrdinalIgnoreCase);
            if (video ? !VideoExtensions.Contains(extension) :
                !String.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(extension, ".pkg", StringComparison.OrdinalIgnoreCase))
                throw new WallpaperSafetyException("壁纸主文件与 Scene 或 Video 类型不符，已拦截。");

            foreach (string path in CacheStore.Files(directory))
            {
                token.ThrowIfCancellationRequested();
                if (UnsafeExtensions.Contains(Path.GetExtension(path)))
                    throw new WallpaperSafetyException("检测到程序、外部脚本、快捷方式或额外压缩包，已拦截壁纸。");
                // Windows executables start with the DOS MZ signature even when renamed.
                using (var stream = File.OpenRead(path))
                {
                    if (stream.ReadByte() == 'M' && stream.ReadByte() == 'Z')
                        throw new WallpaperSafetyException("检测到伪装成其他文件的 Windows 程序，已拦截壁纸。");
                }
            }
        }
    }
}
