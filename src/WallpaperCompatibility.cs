// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace DailyWallpaperPicker
{
    internal sealed class WallpaperCompatibilityException : IOException
    {
        internal WallpaperCompatibilityException(string message) : base(message) { }
        internal WallpaperCompatibilityException(string message, Exception inner) : base(message, inner) { }
    }

    internal static class WallpaperCompatibility
    {
        internal static WallpaperCompatibilityException Unsupported(int format)
        {
            return new WallpaperCompatibilityException("当前 Wallpaper Engine 不支持第 " + format +
                " 版场景包。请在 Steam 更新，退出并重新启动壁纸引擎后重试，或换一张。");
        }

        // Use the installed engine. Steam may have staged a newer, inactive
        // executable under distribution; that version cannot open the project.
        internal static Version InstalledVersion(string engineExe)
        {
            if (String.IsNullOrWhiteSpace(engineExe) || !Path.IsPathRooted(engineExe)) return null;
            try
            {
                if (File.Exists(engineExe))
                {
                    var info = FileVersionInfo.GetVersionInfo(engineExe);
                    if (info.FileMajorPart > 0)
                        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
                }
                string path = Path.Combine(Path.GetDirectoryName(engineExe), "version.json");
                if (!File.Exists(path) || new FileInfo(path).Length > 16384) return null;
                var data = Json.Read<Dictionary<string, object>>(path);
                object value;
                Version version;
                if (data != null && (!data.TryGetValue("success", out value) || Boolean.TrueString.Equals(
                    Convert.ToString(value), StringComparison.OrdinalIgnoreCase)) &&
                    data.TryGetValue("version", out value) && Version.TryParse(value as string, out version))
                    return version;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return null;
        }

        static int ReadFormat(string path)
        {
            CacheStore.NoLinkedAncestors(path);
            if (!File.Exists(path)) return 0;
            using (var input = new BinaryReader(File.OpenRead(path)))
            {
                // Only read the fixed length and ASCII tag. Do not unpack scene content.
                if (input.BaseStream.Length < 12 || input.ReadInt32() != 8) return 0;
                var tag = Encoding.ASCII.GetString(input.ReadBytes(8));
                if (tag.Length != 8 || !tag.StartsWith("PKGV", StringComparison.Ordinal)) return 0;
                int result = 0;
                for (int i = 4; i < 8; i++)
                {
                    if (tag[i] < '0' || tag[i] > '9') return 0;
                    result = result * 10 + tag[i] - '0';
                }
                return result;
            }
        }

        internal static void EnsureSupported(string projectPath, string engineExe)
        {
            if (String.IsNullOrEmpty(projectPath) || !File.Exists(projectPath)) return;
            CacheStore.NoLinkedAncestors(projectPath);
            var data = Json.Read<Dictionary<string, object>>(projectPath);
            object value;
            if (data == null || !data.TryGetValue("type", out value) ||
                !String.Equals(value as string, "scene", StringComparison.OrdinalIgnoreCase)) return;

            string root = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            string file = data.TryGetValue("file", out value) ? value as string : null;
            string package = Path.Combine(root, "scene.pkg");
            if (!String.IsNullOrEmpty(file) && file.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase))
            {
                if (Path.IsPathRooted(file) || file.IndexOf(':') >= 0 || !CacheStore.Under(Path.Combine(root, file), root))
                    throw new IOException("场景包位置不在壁纸目录内。");
                string explicitPackage = Path.GetFullPath(Path.Combine(root, file));
                CacheStore.NoLinkedAncestors(explicitPackage);
                if (File.Exists(explicitPackage)) package = explicitPackage;
            }

            int format = ReadFormat(package);
            if (format < 25) return;
            Version installed = InstalledVersion(engineExe);
            // Observed incompatibility: PKGV0025 fails on 2.8.52, loads on 2.9.23.
            // Do not infer a minimum from the creator's project version or claim
            // that an unknown format or newer build has rendered successfully.
            if (installed != null && installed < new Version(2, 9)) throw Unsupported(format);
        }
    }
}
