// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        static void CompatibilityTests(List<TestResult> results, string fixtureRoot)
        {
            var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "package-formats")).FullName;
            string engine = Path.Combine(root, "wallpaper64.exe");
            string version = Path.Combine(root, "version.json");
            string project = Path.Combine(root, "project.json");
            string package = Path.Combine(root, "scene.pkg");
            Action<string> writeTag = tag => File.WriteAllBytes(package, Encoding.ASCII.GetBytes("\b\0\0\0" + tag));
            Action reject = () =>
            {
                try { WallpaperCompatibility.EnsureSupported(project, engine); }
                catch (WallpaperCompatibilityException ex)
                {
                    Require(ex.Message.Contains("25") && !ex.Message.Contains(root), "Diagnostic should identify format without paths.");
                    return;
                }
                throw new InvalidOperationException("Incompatible package accepted.");
            };

            Check(results, "staged_update_does_not_override_active_engine_version", delegate
            {
                Json.Write(version, new {version="2.8.52", success=true});
                Json.Write(Path.Combine(root, "distribution", "version.json"), new {version="2.9.23"});
                Json.Write(project, new {type="scene", file="scene.json"});
                writeTag("PKGV0025");
                reject();
                Json.Write(version, new {version="2.9.23", success=true});
                WallpaperCompatibility.EnsureSupported(project, engine);
                return new {rechecked=true};
            });
            Check(results, "format_header_video_legacy_and_unknown_version", delegate
            {
                Json.Write(version, new {version="2.8.52"});
                Json.Write(project, new {type="scene", file="scene.json", version="99.0"});
                foreach (string tag in new[]{"PKGV0024", "PKGV0", "PKGV00X5", "XXXX0025"})
                {
                    writeTag(tag);
                    WallpaperCompatibility.EnsureSupported(project, engine);
                }
                writeTag("PKGV0025");
                Json.Write(project, new {type="video", file="movie.mp4"});
                WallpaperCompatibility.EnsureSupported(project, engine);
                Json.Write(project, new {type="scene", file="scene.json"});
                File.WriteAllText(version, "{");
                WallpaperCompatibility.EnsureSupported(project, engine);
                File.Delete(version);
                WallpaperCompatibility.EnsureSupported(project, engine);
                return new {metadataIsNotMinimum=true};
            });
            Check(results, "explicit_nested_package_checked_without_traversal", delegate
            {
                Json.Write(version, new {version="2.8.52"});
                string sub = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
                writeTag("PKGV0025");
                File.Move(package, Path.Combine(sub, "other.pkg"));
                Json.Write(project, new {type="Scene", file="nested/other.pkg"});
                reject();
                Json.Write(project, new {type="Scene", file="../other.pkg"});
                try { WallpaperCompatibility.EnsureSupported(project, engine); }
                catch (IOException) { return new {traversalRejected=true}; }
                throw new InvalidOperationException("Invalid relative scene package.");
            });
            Check(results, "saved_desktop_one_based_monitor_requires_unique_selection", delegate
            {
                var target = new WallpaperBridge(engine, delegate { });
                var path = Path.Combine(root, "config.json");
                var entry = new {file=project};
                Action<object> save = selected => Json.Write(path, new {fixture=new {general=new {
                    wallpaperconfig=new {selectedwallpapers=selected}}}});
                save(new {Monitor0=entry});
                Require(target.SavedCurrent()==project, "Monitor0 failed.");
                save(new {Monitor1=entry});
                Require(target.SavedCurrent()==project && !target.LastReadWasLive, "Monitor1 was not a saved-only read.");
                save(new {Monitor1=entry, Monitor2=entry});
                Require(target.SavedCurrent()==null, "Ambiguous display should not be inferred.");
                return new {single=true};
            });
        }
    }
}
