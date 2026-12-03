// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        static void WallpaperSafetyRegressionTests(List<TestResult> results, string root)
        {
            Check(results, "security_scan_precedes_cache_publication_and_failure_discards_staging", () =>
            {
                string source = Path.Combine(root, "safety-import");
                string cache = Path.Combine(root, "safety-import-cache");
                string destination = Path.Combine(cache, "996001");
                WriteSafetyFixture(source);
                string sourceHash = CacheStore.Hash(Path.Combine(source, "clip.mp4"));
                var refused = new WallpaperSafety((path, token) =>
                {
                    Require(path.EndsWith(".staging") && !Directory.Exists(destination), "Scan ran after publication.");
                    throw new IOException("Fixture scanner refused the file.");
                });
                Rejected(() => CacheStore.Import(source, cache, "996001", 1024,
                    path => refused.ScanAsync(path, CancellationToken.None).GetAwaiter().GetResult()));
                Require(Directory.GetDirectories(cache).Length == 0, "Rejected wallpaper was left staged or published.");
                Require(sourceHash == CacheStore.Hash(Path.Combine(source, "clip.mp4")), "Original Steam copy was changed.");

                int scans = 0;
                var accepted = new WallpaperSafety((path, token) => { scans++; return Task.FromResult(0); });
                string project = CacheStore.Import(source, cache, "996001", 1024,
                    path => accepted.ScanAsync(path, CancellationToken.None).GetAwaiter().GetResult());
                Require(scans == 1 && project == CacheStore.Verify(destination), "Clean wallpaper did not publish after scanning.");
                return new { refusedStageRemoved = true, originalIntact = true, cleanScans = scans };
            });

            Check(results, "security_blocks_scripts_disguised_programs_and_scan_time_changes", () =>
            {
                string source = Path.Combine(root, "safety-content");
                WriteSafetyFixture(source);
                int scans = 0;
                var safety = new WallpaperSafety((path, token) =>
                {
                    scans++;
                    File.AppendAllText(Path.Combine(path, "clip.mp4"), "changed while scanning");
                    return Task.FromResult(0);
                });
                string extra = Path.Combine(source, "extra.CmD");
                File.WriteAllText(extra, "fixture");
                Rejected(() => safety.ScanAsync(source, CancellationToken.None).GetAwaiter().GetResult());
                File.Delete(extra);
                extra = Path.Combine(source, "extra.jpg");
                File.WriteAllBytes(extra, new byte[] { 77, 90, 0, 0 });
                Rejected(() => safety.ScanAsync(source, CancellationToken.None).GetAwaiter().GetResult());
                File.Delete(extra);
                Require(scans == 0, "Structurally unsafe wallpaper reached the scanner.");
                Rejected(() => safety.ScanAsync(source, CancellationToken.None).GetAwaiter().GetResult());
                Require(scans == 1, "The changing file did not reach the injected scanner.");
                return new { structurallyBlocked = 2, mutatedDuringScanBlocked = true };
            });

            Check(results, "security_blocks_old_ready_cache_at_all_wallpaper_entry_points", () =>
            {
                string source = Path.Combine(root, "safety-legacy");
                string data = Path.Combine(root, "safety-legacy-data");
                WriteSafetyFixture(source);
                string project = CacheStore.Import(source, Path.Combine(data, "cache"), "996002", 1024);
                DateTime now = new DateTime(2026, 11, 22, 16, 0, 0, DateTimeKind.Utc);
                var state = new AppState { BatchId = Schedule.Due(now) };
                state.Candidates.Add(new Candidate { Id = "996002", Ready = true, CachePath = Path.GetDirectoryName(project), ProjectPath = project });
                Json.Write(Path.Combine(data, "config.json"), new PickerConfig { WallpaperExe = "forbidden.exe" });
                string stateFile = Path.Combine(data, "state.json");
                int scans = 0;
                var bridge = new CacheRegressionBridge();
                Action<PickerController>[] uses =
                {
                    c => c.AcquireHoverPreviewAsync("996002").GetAwaiter().GetResult().Dispose(),
                    c => c.PreviewAsync("996002").GetAwaiter().GetResult(),
                    c => c.ApplyAsync("996002").GetAwaiter().GetResult()
                };
                foreach (var use in uses)
                {
                    Json.Write(stateFile, state);
                    var controller = new PickerController(data, () => now, null, CancellationToken.None, bridge, null,
                        (path, token) => { scans++; throw new IOException("Fixture scanner blocked cached wallpaper."); });
                    string rejection = Rejected(() => use(controller));
                    Require(rejection.Contains("Fixture scanner blocked cached wallpaper"), "Entry stopped before exercising its scanner gate.");
                }
                Require(scans == uses.Length && bridge.PreviewCalls == 0 && bridge.ApplyCalls == 0, "Old Ready state bypassed the scan.");
                return new { entriesBlocked = scans, previewCalls = bridge.PreviewCalls, applyCalls = bridge.ApplyCalls };
            });
        }

        static void WriteSafetyFixture(string root)
        {
            Directory.CreateDirectory(root);
            Json.Write(Path.Combine(root, "project.json"), new { type = "video", file = "clip.mp4" });
            File.WriteAllText(Path.Combine(root, "clip.mp4"), "harmless fixture");
        }
    }
}
