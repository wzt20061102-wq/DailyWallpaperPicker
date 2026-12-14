// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        sealed class LibraryBridge : WallpaperBridge
        {
            public string Previewed, Applied;
            public LibraryBridge() : base("fixture-library.exe", value => { }) { }
            public override Task Preview(string project) { Previewed = project; return Task.FromResult(0); }
            public override Task Apply(string project) { Applied = project; return Task.FromResult(0); }
        }

        static void LibraryTests(List<TestResult> results, string root)
        {
            DateTime now = new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc);
            Check(results, "library_favorite_persistence_retention_and_removal", () =>
            {
                string data = Path.Combine(root, "library-favorite");
                string stateFile = Path.Combine(data, "state.json");
                Json.Write(Path.Combine(data, "config.json"), new PickerConfig { WallpaperExe = "fixture.exe" });
                var state = new AppState { BatchId = Schedule.Due(now) };
                state.Candidates.Add(new Candidate { Id = "88101", Title = "Forest", Ready = true, Visual = new[] { 0.1, 0.5 } });
                state.Candidates.Add(new Candidate { Id = "88102" });
                Json.Write(stateFile, state);
                var controller = new PickerController(data, () => now);
                Rejected(() => controller.ToggleFavorite("88102"));
                Rejected(() => controller.ToggleFavorite("../88101"));
                controller.ToggleFavorite("88101");
                state = Json.Read<AppState>(stateFile);
                Require(state.Favorites.Single().Visual[1] == 0.5 && state.Choices.Count == 0, "Pin changed choices or lost metadata.");
                state.Candidates.Clear();
                Json.Write(stateFile, state);
                string directory = Path.Combine(data, "cache", "88101");
                Directory.CreateDirectory(directory);
                string current = Path.Combine(root, "fixture-current", "project.json");
                controller = new PickerController(data, () => now);
                Require(!controller.FindCleanupCandidates(current, null).Contains(directory), "Pinned cache was not protected.");
                controller.ToggleFavorite("88101");
                Require(controller.FindCleanupCandidates(current, null).Contains(directory), "Unpinned cache remained permanently protected.");
                Require(Json.Read<AppState>(stateFile).Favorites.Count == 0, "Unpin did not persist.");
                return new { retainedAndReleased = true };
            });

            Check(results, "library_history_rebuilds_owned_paths_and_only_explicit_use_applies", () =>
            {
                string data = Path.Combine(root, "library-history");
                string source = Path.Combine(root, "library-source");
                WriteSafetyFixture(source);
                string project = CacheStore.Import(source, Path.Combine(data, "cache"), "88103", 1024);
                Json.Write(Path.Combine(data, "config.json"), new PickerConfig { WallpaperExe = "fixture.exe" });
                var state = new AppState { BatchId = Schedule.Due(now) };
                state.Choices.Add(new Choice { Id = "88103", CachePath = source, Tags = new[] { "Video" } });
                Json.Write(Path.Combine(data, "state.json"), state);
                var bridge = new LibraryBridge();
                int scans = 0;
                var controller = new PickerController(data, () => now, null, CancellationToken.None, bridge, null,
                    (path, token) => { scans++; return Task.FromResult(0); });
                controller.ToggleFavorite("88103");
                Rejected(() => controller.PreviewLibraryAsync("88104").GetAwaiter().GetResult());
                controller.PreviewLibraryAsync("88103").GetAwaiter().GetResult();
                Require(bridge.Previewed == project && bridge.Applied == null && scans > 0, "Preview did not use only the verified local cache.");
                controller.ApplyLibraryAsync("88103").GetAwaiter().GetResult();
                var choice = controller.State.Choices.Single();
                Require(bridge.Applied == project && choice.CachePath == Path.GetDirectoryName(project), "Legacy path escaped owned storage.");
                Require(choice.Item.Title.Contains("88103") && choice.Item.CachePath == null, "Legacy title or metadata did not migrate.");
                Require(controller.State.Candidates.Count == 0 && !controller.Busy, "Library modified today's selection.");
                return new { scans, historyCount = controller.State.Choices.Count };
            });

            Check(results, "library_missing_or_rejected_cache_never_reaches_engine", () =>
            {
                string data = Path.Combine(root, "library-rejected");
                string source = Path.Combine(root, "library-rejected-source");
                WriteSafetyFixture(source);
                CacheStore.Import(source, Path.Combine(data, "cache"), "88105", 1024);
                Json.Write(Path.Combine(data, "config.json"), new PickerConfig { WallpaperExe = "fixture.exe" });
                var state = new AppState { BatchId = Schedule.Due(now) };
                state.Favorites.Add(new Candidate { Id = "88105", Ready = true, CachePath = source });
                state.Favorites.Add(new Candidate { Id = "88106", Ready = true, CachePath = source });
                Json.Write(Path.Combine(data, "state.json"), state);
                var bridge = new LibraryBridge();
                int scans = 0;
                var controller = new PickerController(data, () => now, null, CancellationToken.None, bridge, null,
                    (path, token) => { scans++; throw new IOException("fixture refusal"); });
                Rejected(() => controller.PreviewLibraryAsync("88105").GetAwaiter().GetResult());
                Rejected(() => controller.ApplyLibraryAsync("88105").GetAwaiter().GetResult());
                Rejected(() => controller.ApplyLibraryAsync("88106").GetAwaiter().GetResult());
                Require(scans == 2 && bridge.Previewed == null && bridge.Applied == null && !controller.Busy, "Unavailable item bypassed library guard.");
                return new { scans };
            });

            Check(results, "preferences_and_library_open_from_local_data_without_engine", () =>
            {
                var tags = PreferencesWindow.SplitList("  Scenic  \r\nscenic\r\n A, B\n \n");
                Require(tags.SequenceEqual(new[] { "Scenic", "A, B" }), "Filter rows lost punctuation or retained duplicates.");
                string data = Path.Combine(root, "library-dialog");
                Json.Write(Path.Combine(data, "config.json"), new PickerConfig { WallpaperExe = "fixture.exe" });
                var controller = new PickerController(data, () => now);
                var settings = new PreferencesWindow(controller);
                var library = new LibraryWindow(controller);
                Require(settings.Content != null && library.Content != null, "Dialog content missing.");
                settings.Close();
                library.Close();
                return new { dialogs = 2, tags = tags.Length };
            });
        }
    }
}
