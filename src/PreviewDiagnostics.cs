// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DailyWallpaperPicker
{
    // The engine may create a window even when it cannot load the scene.
    // Its shared log can establish a failure, never successful rendering.
    internal sealed class PreviewDiagnostics
    {
        const int MaxBytes = 64 * 1024;
        readonly string file;
        readonly Regex openError;
        readonly long offset;
        readonly byte[] checkpoint;

        internal static PreviewDiagnostics ForProject(string exe, string project)
        {
            var data = Json.Read<Dictionary<string, object>>(project);
            object file;
            string relative = data.TryGetValue("file", out file) ? file as string : null;
            return new PreviewDiagnostics(exe, project, relative);
        }

        internal PreviewDiagnostics(string exe, string project, string relative = null)
        {
            file = Path.Combine(Path.GetDirectoryName(exe), "log.txt");
            string directory = Path.GetDirectoryName(Path.GetFullPath(project)).Replace('\\', '/') + "/";
            string names = @"scene\.pkg|scene\.json|project\.json";
            if (!String.IsNullOrEmpty(relative) && !Path.IsPathRooted(relative) && relative.IndexOf(':') < 0)
            {
                string media = Path.GetFullPath(Path.Combine(directory, relative)).Replace('\\', '/');
                if (media.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
                    names += "|" + Regex.Escape(media.Substring(directory.Length));
            }
            // A bare "Failed opening: scene.json" could refer to another open request.
            openError = new Regex(@"^(?:[0-9T:Z.\-]+,\s*[0-9]+:\s*)?(?:Cannot open|Failed opening(?: video(?: \([^)]*\))?)?:)\s*""?"
                + Regex.Escape(directory) + @"(?<file>" + names + @")""?"
                + @"(?:,\s*version\s+(?<version>[0-9]{1,9})\s+not supported\.?|,.*)?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            try
            {
                using (var log = Open())
                {
                    offset = log.BaseStream.Length;
                    int count = (int)Math.Min(offset, 64);
                    log.BaseStream.Position = offset - count;
                    checkpoint = log.ReadBytes(count);
                }
            }
            catch (FileNotFoundException) { } // The engine may create the log on first use.
            catch (IOException) { offset = -1; } // An unknown baseline must not replay old errors.
            catch (UnauthorizedAccessException) { offset = -1; }
        }

        BinaryReader Open()
        {
            return new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        }

        string ReadChanges()
        {
            if (offset < 0) return "";
            try
            {
                using (var log = Open())
                {
                    long end = log.BaseStream.Length;
                    long start = offset;
                    // A replacement or truncation may already have grown past the old length.
                    if (end < offset) start = 0;
                    else if (offset > 0)
                    {
                        log.BaseStream.Position = offset - checkpoint.Length;
                        if (!checkpoint.SequenceEqual(log.ReadBytes(checkpoint.Length))) start = 0;
                    }
                    // Re-read the bounded suffix so split writes (including UTF-8) can complete.
                    long position = Math.Max(start, end - MaxBytes);
                    log.BaseStream.Position = position;
                    string text = Encoding.UTF8.GetString(log.ReadBytes((int)(end - position)));
                    if (position > start)
                    {
                        int newline = text.IndexOf('\n');
                        return newline < 0 ? "" : text.Substring(newline + 1);
                    }
                    return text.TrimStart('\uFEFF');
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        internal void ThrowIfFailed()
        {
            bool failed = false;
            using (var lines = new StringReader(ReadChanges()))
            {
                string line;
                while ((line = lines.ReadLine()) != null)
                {
                    var match = openError.Match(line.Trim().Replace('\\', '/'));
                    if (!match.Success) continue;
                    int version;
                    if (match.Groups["file"].Value.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase)
                        && Int32.TryParse(match.Groups["version"].Value, out version))
                        throw WallpaperCompatibility.Unsupported(version);
                    failed = true;
                }
            }
            if (failed) throw new IOException("Wallpaper Engine 无法加载这张壁纸。请重新下载或选择其他壁纸。");
        }
    }
}
