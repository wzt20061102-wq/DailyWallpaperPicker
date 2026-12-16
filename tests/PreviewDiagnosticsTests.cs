// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        private static void PreviewDiagnosticsTests(List<TestResult> results, string fixtureRoot)
        {
            // Only the synthetic engine log is written. The project path is a matching key.
            const string project = "D:/cache/123/project.json";
            const string prefix = "2001-01-01T00:00:00Z, 1234: ";
            const string fallback = prefix + "Failed opening: scene.json\r\n";
            const string failure = prefix + "Cannot open D:/cache/123/scene.pkg, version 25 not supported.\r\n" + fallback;
            string root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "preview-log")).FullName;
            string engine = Path.Combine(root, "FixtureWallpaperEngine.exe");
            string log = Path.Combine(root, "log.txt");

            Check(results, "preview_only_attributes_video_failure_to_selected_file", delegate
            {
                var diagnostics = new PreviewDiagnostics(engine, project, "video/test (1).mp4");
                string line = prefix + "Failed opening video (DirectShow, LAV, VMR9): D:/cache/123/video/test (1).mp4\r\n";
                File.AppendAllText(log, line.Replace("(1)", "(2)"));
                diagnostics.ThrowIfFailed();
                File.AppendAllText(log, line);
                RequirePreviewFailure(diagnostics, false);
                return new {exactVideo=true};
            });

            Check(results, "preview_ignores_old_unrelated_and_unqualified_errors", delegate
            {
                File.WriteAllText(log, failure);
                var diagnostics = new PreviewDiagnostics(engine, project);
                File.AppendAllText(log, failure.Replace("/123/", "/1234/"));
                diagnostics.ThrowIfFailed();
                File.AppendAllText(log, failure);
                RequirePreviewFailure(diagnostics, true);
                return new { oldIgnored = true, siblingIgnored = true, currentRejected = true };
            });
            Check(results, "preview_detects_delayed_split_error_after_missing_log", delegate
            {
                File.Delete(log);
                var diagnostics = new PreviewDiagnostics(engine, project);
                diagnostics.ThrowIfFailed();
                int split = failure.IndexOf(".pkg", StringComparison.Ordinal);
                File.WriteAllText(log, failure.Substring(0, split));
                diagnostics.ThrowIfFailed();
                File.AppendAllText(log, failure.Substring(split));
                RequirePreviewFailure(diagnostics, true);
                return new { missingIgnored = true, splitWriteDetected = true };
            });
            Check(results, "preview_detects_truncated_and_regrown_log", delegate
            {
                File.WriteAllText(log, new string('x', 512));
                var diagnostics = new PreviewDiagnostics(engine, project);
                File.WriteAllText(log, prefix + "Failed opening: \"D:\\CACHE\\123\\scene.json\"\r\n");
                RequirePreviewFailure(diagnostics, false);
                diagnostics = new PreviewDiagnostics(engine, project);
                File.WriteAllText(log, failure);
                RequirePreviewFailure(diagnostics, true);
                return new { shorterDetected = true, regrownDetected = true };
            });
            Check(results, "preview_does_not_replay_errors_after_locked_baseline", delegate
            {
                File.WriteAllText(log, failure);
                PreviewDiagnostics diagnostics;
                using (File.Open(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    diagnostics = new PreviewDiagnostics(engine, project);
                diagnostics.ThrowIfFailed();
                return new { lockedBaselineIgnored = true };
            });
        }

        private static void RequirePreviewFailure(PreviewDiagnostics diagnostics, bool unsupported)
        {
            try { diagnostics.ThrowIfFailed(); }
            catch (IOException error)
            {
                Require((error is WallpaperCompatibilityException) == unsupported, "Wrong preview error category.");
                Require(error.Message.Contains("Wallpaper Engine"), "Preview error did not identify the engine.");
                Require(!unsupported || error.Message.Contains("25"), "Preview error omitted the package version.");
                Require(error.Message.IndexOf("cache", StringComparison.OrdinalIgnoreCase) < 0
                    && !error.Message.Contains("1234") && !error.Message.Contains("2001-01-01"),
                    "Preview error exposed private log data.");
                return;
            }
            throw new InvalidOperationException("Current project failure was missed.");
        }
    }
}
