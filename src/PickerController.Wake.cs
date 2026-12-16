// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        readonly SemaphoreSlim wakeGate = new SemaphoreSlim(1, 1);
        WakePlayback observedPlayback;
        int wakeRevision;

        // Only the most recent explicit choice from this picker is eligible.
        // A saved path, a favorite or an item downloaded in the background is
        // insufficient. Paths for commands are always rebuilt from an owned ID.
        string WakeChoice()
        {
            var last = state.Choices.FirstOrDefault();
            return last != null && LibraryId(last.Id) ? last.Id : null;
        }

        bool WakeAllowed(string id, int revision)
        {
            return revision == wakeRevision && id != null && id == WakeChoice() && !state.Paused &&
                !acting && !disliking && String.IsNullOrEmpty(wallpaper.PreviewPath);
        }

        static bool IsObservedChoice(WakePlayback value, string directory)
        {
            if (value == null || value.Empty || String.IsNullOrEmpty(value.Stamp) ||
                String.IsNullOrEmpty(value.Path) || String.IsNullOrEmpty(value.SavedPath) ||
                !CacheStore.Under(value.Path, directory) || !CacheStore.Under(value.SavedPath, directory)) return false;
            string project = Path.Combine(directory, "project.json");
            CacheStore.NoLinkedAncestors(project);
            return WallpaperBridge.SameProject(value.Path, project) && WallpaperBridge.SameProject(value.SavedPath, project);
        }

        internal Task ObservePlaybackAsync(CancellationToken token)
        {
            return CheckPlaybackAsync(false, token);
        }

        internal Task RecoverAfterWakeAsync(string reason, CancellationToken token)
        {
            return CheckPlaybackAsync(true, token);
        }

        async Task CheckPlaybackAsync(bool wake, CancellationToken signal)
        {
            if (!await wakeGate.WaitAsync(0, signal).ConfigureAwait(false)) return;
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(signal, cancellation))
            try
            {
                CancellationToken token = linked.Token;
                token.ThrowIfCancellationRequested();
                string id;
                int revision;
                WakePlayback previous;
                lock (sync)
                {
                    id = WakeChoice();
                    revision = wakeRevision;
                    if (!WakeAllowed(id, revision)) return;
                    previous = observedPlayback;
                }
                string directory = OwnedCachePath(id, Path.Combine(cache, id));
                var current = await wallpaper.ProbePlaybackAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (IsObservedChoice(current, directory))
                {
                    lock (sync)
                    {
                        if (!WakeAllowed(id, revision)) return;
                        observedPlayback = current;
                    }
                    if (wake || previous == null) LogSafely(wake ? "WAKE already playing" : "WAKE playback observed");
                    return;
                }

                // Consume the observation once. In particular, never re-use it
                // after a manual change, an uncertain read or a failed attempt.
                lock (sync)
                {
                    if (!WakeAllowed(id, revision)) return;
                    observedPlayback = null;
                }
                if (!wake || previous == null || !previous.SameSelection(current) || !current.ConfirmedBlank)
                {
                    if (wake) LogSafely("WAKE skipped: no matching playback before sleep or selection changed");
                    return;
                }

                await cleanupGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    // Share the safety gate with cache import and ordinary playback.
                    // A safety scan can take time, so check the live selection again
                    // afterwards and reserve the desktop only for the final command.
                    string project = await Task.Run(async () => CheckCompatibility(
                        await wallpaperSafety.VerifyCacheAsync(directory, token).ConfigureAwait(false)), token).ConfigureAwait(false);
                    if (!WallpaperBridge.SameProject(previous.SavedPath, project)) return;
                    var fingerprint = HoverPreviewVerifier.Fingerprint(directory);
                    lock (sync) if (!WakeAllowed(id, revision)) return;
                    var latest = await wallpaper.ProbePlaybackAsync(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (!current.SameSelection(latest) || !latest.ConfirmedBlank ||
                        fingerprint != HoverPreviewVerifier.Fingerprint(directory))
                    {
                        LogSafely("WAKE skipped: playback, selection or files changed");
                        return;
                    }
                    lock (sync)
                    {
                        if (!WakeAllowed(id, revision)) return;
                        acting = true;
                        activeCache = directory;
                    }
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        bool restored = await wallpaper.ReopenOnWakeAsync(project, latest, token).ConfigureAwait(false);
                        lock (sync)
                        {
                            if (restored && revision == wakeRevision && !state.Paused)
                                observedPlayback = wallpaper.ConfirmedPlayback;
                        }
                        LogSafely(restored ? "WAKE restored and confirmed" : "WAKE restoration not confirmed");
                    }
                    finally
                    {
                        lock (sync) { activeCache = null; acting = false; }
                    }
                }
                finally { cleanupGate.Release(); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lock (sync) observedPlayback = null;
                LogSafely("WAKE check skipped: " + ex.GetType().Name);
            }
            finally { wakeGate.Release(); }
        }
    }
}
