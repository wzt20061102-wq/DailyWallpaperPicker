// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        static void WakeRecoveryTests(List<TestResult> results, string fixtureRoot)
        {
            string root = Path.Combine(fixtureRoot, "wake");
            Check(results, "wake_matches_mixed_separators_but_not_another_steam_library", delegate
            {
                const string active = @"D:\Library\apps\wallpaper64.exe";
                Require(WallpaperBridge.MatchesEnginePath(active, @"D:/library\apps\wallpaper64.exe"), "Mixed delimiters hid the running engine.");
                Require(!WallpaperBridge.MatchesEnginePath(active, @"D:/other\apps\wallpaper64.exe"), "Different library accepted.");
                Require(!WallpaperBridge.MatchesEnginePath(active, "wallpaper64.exe"), "Relative path accepted.");
                return new { matched = true };
            });
            Check(results, "wake_requires_observation_and_restores_once_after_two_blank_reads", delegate
            {
                var f = new WakeFixture(Path.Combine(root, "once"));
                string before = Json.Encode(f.Controller.State);
                f.Recover();
                f.RequireSkipped();

                f.Observe(f.Live());
                Task duplicate = null;
                f.DuringScan = () => duplicate = f.Controller.RecoverAfterWakeAsync("display-on", CancellationToken.None);
                f.Recover();
                Require(duplicate != null, "The scanner never ran.");
                duplicate.GetAwaiter().GetResult();
                f.Recover();
                Require(f.Reopens == 1 && f.Opened == f.Project && f.Applies == 0, "Wake must reopen the selected project once.");
                Require(f.BlanksAtOpen >= 2 && f.ScannedAtOpen == Path.GetDirectoryName(f.Project),
                    "Reopened without two confirmed blanks and a scan of the selected cache.");
                Require(f.Expected != null && f.Expected.ConfirmedBlank && f.Expected.SavedPath == f.Project &&
                    f.Expected.Stamp == WakeFixture.Stamp, "The final command lost its selection guard.");
                Require(!f.Controller.Busy && before == Json.Encode(f.Controller.State), "Recovery changed picker state or history.");
                return new { reopens = f.Reopens, blankReads = f.BlanksAtOpen };
            });

            Check(results, "wake_rejects_untrusted_and_older_observations", delegate
            {
                var f = new WakeFixture(Path.Combine(root, "baseline"), includeOlder: true);
                foreach (var sample in new[] {
                    new WakePlayback { SavedPath = f.Project, Stamp = WakeFixture.Stamp },
                    new WakePlayback { Path = f.Other, SavedPath = f.Project, Stamp = WakeFixture.Stamp },
                    new WakePlayback { Path = f.Project, SavedPath = f.Other, Stamp = WakeFixture.Stamp },
                    new WakePlayback { Path = f.Project, SavedPath = f.Project },
                    new WakePlayback { Path = f.Other, SavedPath = f.Other, Stamp = WakeFixture.Stamp },
                    new WakePlayback { Path = f.Older, SavedPath = f.Older, Stamp = WakeFixture.Stamp }
                })
                {
                    f.Observe(f.Live());
                    f.Observe(sample);
                    f.Reading.SavedPath = sample.SavedPath;
                    f.Reading.Stamp = sample.Stamp;
                    f.Recover();
                    f.RequireSkipped();
                }
                Require(f.Scans == 0, "An untrusted observation reached the scanner.");
                return new { olderChoiceRejected = true, externalProjectRejected = true };
            });

            Action<string, Action<WakeFixture>> skip = (name, arrange) =>
                Check(results, "wake_skips_" + name, delegate
                {
                    var f = new WakeFixture(Path.Combine(root, name));
                    f.Observe(f.Live());
                    arrange(f);
                    f.Recover();
                    f.RequireSkipped();
                    Require(f.Scans == 0, "An ineligible first read caused a scan.");
                    return new { reopens = f.Reopens };
                });
            skip("already_playing", f => f.Reading = f.Live());
            skip("manual_change", f => { f.Reading.Empty = false; f.Reading.Path = f.Other; });
            skip("changed_selection", f => f.Reading.SavedPath = f.Other);
            skip("new_engine", f => f.Reading.Stamp = "other-instance");
            skip("ambiguous_read", f => f.Reading.Empty = false);
            skip("missing_read", f => f.Reading = null);
            skip("probe_failure", f => f.FailProbe = true);
            skip("paused", f => f.Controller.SetPaused(true));
            skip("tampered_cache", f => File.AppendAllText(Path.Combine(Path.GetDirectoryName(f.Project), "clip.mp4"), "changed"));

            Action<string, Action<WakeFixture>> interrupt = (name, change) =>
                Check(results, "wake_stops_on_" + name + "_during_scan", delegate
                {
                    var f = new WakeFixture(Path.Combine(root, name));
                    f.Observe(f.Live());
                    f.DuringScan = () => change(f);
                    f.Recover();
                    Require(f.Scans > 0, "The intended scan-time change did not run.");
                    f.RequireSkipped();
                    return new { scans = f.Scans, reopens = f.Reopens };
                });
            interrupt("manual_switch", f => { f.Reading = f.Live(); f.Reading.Path = f.Other; });
            interrupt("engine_restart", f => f.Reading = new WakePlayback {
                Empty = true, SavedPath = f.Project, Stamp = "restarted" });
            interrupt("playback_resumed", f => f.Reading = f.Live());
            interrupt("readback_loss", f => f.FailProbe = true);
            interrupt("pause", f => f.Controller.SetPaused(true));
            interrupt("scanner_failure", f => { throw new IOException("Fixture scan refused."); });

            Check(results, "wake_cancellation_during_scan_prevents_reopen", delegate
            {
                var f = new WakeFixture(Path.Combine(root, "cancel"));
                f.Observe(f.Live());
                using (var signal = new CancellationTokenSource())
                {
                    f.DuringScan = signal.Cancel;
                    try { f.Controller.RecoverAfterWakeAsync("resume", signal.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { }
                    Require(signal.IsCancellationRequested, "The cancellation callback did not run.");
                }
                f.RequireSkipped();
                return new { cancelled = true };
            });

            Check(results, "wake_checks_scene_compatibility_before_reopen", delegate
            {
                var f = new WakeFixture(Path.Combine(root, "scene"), scene: true);
                Json.Write(f.VersionFile, new { version = "2.8.52" });
                f.Observe(f.Live());
                f.Recover();
                f.RequireSkipped();
                Json.Write(f.VersionFile, new { version = "2.9.23" });
                f.Observe(f.Live());
                f.Recover();
                Require(f.Reopens == 1 && f.Opened == f.Project, "The supported scene control failed.");
                return new { rejectedOldVersion = true, reopens = f.Reopens };
            });

            Check(results, "wake_failed_command_releases_controller_without_retry_or_rollback", delegate
            {
                var f = new WakeFixture(Path.Combine(root, "command"));
                f.Observe(f.Live());
                f.FailOpen = true;
                f.Recover();
                f.Recover();
                Require(!f.Controller.Busy && f.Reopens == 1 && f.Applies == 0, "Failed command was retried or rolled back.");
                f.FailOpen = false;
                f.Observe(f.Live());
                f.Recover();
                Require(f.Reopens == 2 && !f.Controller.Busy, "Fresh recovery remained blocked.");
                return new { attempts = f.Reopens };
            });
        }

        sealed class WakeFixture : WallpaperBridge
        {
            internal const string Stamp = "engine/display/config";
            internal readonly string Project, Other, Older, VersionFile;
            internal readonly PickerController Controller;
            internal WakePlayback Reading, Expected;
            internal Action DuringScan;
            internal bool FailProbe, FailOpen;
            internal int Reopens, Applies, Scans, BlanksAtOpen;
            internal string Opened, ScannedAtOpen;
            int blankReads;
            string scanned;

            internal WakeFixture(string root, bool includeOlder = false, bool scene = false)
                : base(Path.Combine(root, "engine", "wallpaper64.exe"), delegate { })
            {
                string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
                Other = Path.Combine(source, "project.json");
                if (scene)
                {
                    Json.Write(Other, new { type = "scene", file = "scene.json" });
                    File.WriteAllBytes(Path.Combine(source, "scene.pkg"), Encoding.ASCII.GetBytes("\b\0\0\0PKGV0025"));
                }
                else WriteSafetyFixture(source);

                string cache = Path.Combine(root, "cache");
                Project = CacheStore.Import(source, cache, "997001", 1024);
                var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
                var state = new AppState { BatchId = Schedule.Due(now) };
                state.Choices.Add(new Choice { Id = "997001", CachePath = Path.GetDirectoryName(Project) });
                if (includeOlder)
                {
                    Older = CacheStore.Import(source, cache, "997002", 1024);
                    state.Choices.Add(new Choice { Id = "997002", CachePath = Path.GetDirectoryName(Older) });
                }
                Json.Write(Path.Combine(root, "state.json"), state);
                VersionFile = Path.Combine(root, "engine", "version.json");
                Json.Write(Path.Combine(root, "config.json"), new PickerConfig {
                    WallpaperExe = Path.Combine(root, "engine", "wallpaper64.exe") });
                Controller = new PickerController(root, () => now,
                    delegate { throw new InvalidOperationException("Unexpected Steam call."); },
                    CancellationToken.None, this, null, (directory, token) =>
                    {
                        Scans++;
                        if (DuringScan != null) DuringScan();
                        scanned = directory;
                        return Task.FromResult(0);
                    });
                Reading = Blank();
            }

            internal WakePlayback Live()
            {
                return new WakePlayback { Path = Project, SavedPath = Project, Stamp = Stamp };
            }

            WakePlayback Blank()
            {
                return new WakePlayback { Empty = true, SavedPath = Project, Stamp = Stamp };
            }

            internal void Observe(WakePlayback sample)
            {
                Reading = sample;
                Controller.ObservePlaybackAsync(CancellationToken.None).GetAwaiter().GetResult();
                Reading = Blank();
                blankReads = 0;
            }

            internal void Recover()
            {
                Controller.RecoverAfterWakeAsync("resume", CancellationToken.None).GetAwaiter().GetResult();
            }

            internal void RequireSkipped()
            {
                Require(Reopens == 0 && Applies == 0 && !Controller.Busy, "Unexpected wallpaper command or busy flag.");
            }

            internal override Task<WakePlayback> ProbePlaybackAsync(CancellationToken token)
            {
                if (FailProbe) throw new IOException("Fixture readback unavailable.");
                if (Reading != null && Reading.ConfirmedBlank) blankReads++;
                return Task.FromResult(Reading);
            }

            internal override Task<bool> ReopenOnWakeAsync(string project, WakePlayback expected, CancellationToken token)
            {
                Interlocked.Increment(ref Reopens);
                Opened = project;
                Expected = expected;
                BlanksAtOpen = blankReads;
                ScannedAtOpen = scanned;
                if (FailOpen) throw new IOException("Fixture reopen failed.");
                return Task.FromResult(true);
            }

            public override Task Apply(string project)
            {
                Applies++;
                return Task.FromResult(0);
            }
        }
    }
}
