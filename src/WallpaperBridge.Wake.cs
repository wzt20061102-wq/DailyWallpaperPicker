// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DailyWallpaperPicker
{
    // Never persisted. Empty is positive evidence from the console helper,
    // not the result of a timeout, invalid filename or missing process.
    internal sealed class WakePlayback
    {
        public string Path, SavedPath, Stamp;
        public bool Empty;

        internal bool SameSelection(WakePlayback other)
        {
            return other != null && !String.IsNullOrEmpty(Stamp) && Stamp == other.Stamp &&
                !String.IsNullOrEmpty(SavedPath) &&
                String.Equals(SavedPath, other.SavedPath, StringComparison.OrdinalIgnoreCase);
        }

        internal bool ConfirmedBlank { get { return Empty && Path == null; } }
    }

    public partial class WallpaperBridge
    {
        // Used only immediately after this bridge has verified an explicit
        // switch. Do not wait for the next periodic observation before sleep.
        internal WakePlayback ConfirmedPlayback { get; private set; }

        void CaptureConfirmedPlayback(string project, string path)
        {
            try
            {
                var saved = ReadWakeSelection();
                if (saved == null || !SameProject(saved.SavedPath, project)) return;
                saved.Path = path;
                ConfirmedPlayback = saved;
            }
            catch (Exception) { ConfirmedPlayback = null; } // A successful switch stands on its own.
        }

        // Steam library paths can use both separators in a single absolute path.
        internal static bool MatchesEnginePath(string running, string configured)
        {
            return !String.IsNullOrWhiteSpace(running) && !String.IsNullOrWhiteSpace(configured) &&
                Path.IsPathRooted(running) && Path.IsPathRooted(configured) &&
                String.Equals(Path.GetFullPath(running), Path.GetFullPath(configured), StringComparison.OrdinalIgnoreCase);
        }

        string EngineInstance()
        {
            string id = null;
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (process)
            {
                if (process.SessionId != session) continue;
                if (!MatchesEnginePath(process.MainModule.FileName, exe)) continue;
                if (id != null) return null;
                id = process.Id + "/" + process.StartTime.ToUniversalTime().Ticks;
            }
            return id;
        }

        WakePlayback ReadWakeSelection()
        {
            var screens = Screen.AllScreens;
            if (screens.Length != 1 || !String.IsNullOrEmpty(PreviewPath)) return null;
            var instance = EngineInstance();
            var saved = ReadConfig(true);
            if (instance == null || saved == null) return null;
            return new WakePlayback {
                SavedPath = saved.Path,
                Stamp = instance + "/" + screens[0].DeviceName + "/" + saved.Hash + "/" + saved.WriteUtc.Ticks
            };
        }

        internal virtual async Task<WakePlayback> ProbePlaybackAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var before = ReadWakeSelection();
            if (before == null) return null;
            var reply = await QueryPlaybackAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!before.SameSelection(ReadWakeSelection())) return null;
            before.Empty = reply.empty;
            before.Path = reply.empty ? null : Path.GetFullPath(reply.path);
            return before;
        }

        // Do not call Apply here. A failed recovery must never roll back a
        // different selection made in Wallpaper Engine while the PC was waking.
        internal virtual async Task<bool> ReopenOnWakeAsync(string project, WakePlayback expected, CancellationToken token)
        {
            ConfirmedPlayback = null;
            if (expected == null || !expected.ConfirmedBlank || !SameProject(expected.SavedPath, project)) return false;
            var diagnostics = PreviewDiagnostics.ForProject(exe, project);
            var command = "-control openWallpaper -file " + Processes.Quote(project) + " -monitor 0";
            if (!expected.SameSelection(ReadWakeSelection())) return false;
            token.ThrowIfCancellationRequested();
            var result = await Processes.Run(exe, command, Path.GetDirectoryName(exe), 15, token).ConfigureAwait(false);
            if (result.ExitCode != 0) return false;
            diagnostics.ThrowIfFailed();
            await Task.Delay(1200, token).ConfigureAwait(false);
            var current = await ProbePlaybackAsync(token).ConfigureAwait(false);
            diagnostics.ThrowIfFailed();
            if (current == null || current.Empty ||
                !SameProject(current.Path, project) || !SameProject(current.SavedPath, project)) return false;
            ConfirmedPlayback = current;
            return true;
        }
    }
}
