// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        // Persist presentation metadata only. A saved path or Ready flag must
        // never give a library item permission to launch an arbitrary file.
        static Candidate LibraryMetadata(Candidate item)
        {
            return new Candidate
            {
                Id = item.Id, Title = item.Title, Tags = item.Tags, Pool = item.Pool,
                FileSize = item.FileSize, Visual = item.Visual
            };
        }

        internal static bool LibraryId(string id)
        {
            return !String.IsNullOrEmpty(id) && id.Length <= 20 && id.All(x => x >= '0' && x <= '9');
        }

        internal static Candidate HistoryMetadata(Choice choice)
        {
            return choice.Item != null && choice.Item.Id == choice.Id
                ? LibraryMetadata(choice.Item)
                : new Candidate { Id = choice.Id, Tags = choice.Tags, Title = "工坊作品 " + choice.Id };
        }

        public void ToggleFavorite(string id)
        {
            if (!LibraryId(id)) throw new IOException("无效的壁纸编号。");
            lock (sync)
            {
                cancellation.ThrowIfCancellationRequested();
                if (acting || disliking) throw new IOException("正在处理壁纸，请稍后再试。");
                var previous = state.Favorites;
                var next = previous.Where(i => i.Id != id).ToList();
                bool removing = next.Count != previous.Count;
                if (!removing)
                {
                    var item = state.Candidates.FirstOrDefault(i => i.Id == id && i.Ready && !i.SafetyBlocked);
                    if (item == null)
                    {
                        var history = state.Choices.FirstOrDefault(i => i.Id == id);
                        if (history == null) throw new IOException("请从已就绪的候选或使用历史中收藏。");
                        item = HistoryMetadata(history);
                    }
                    next.Insert(0, LibraryMetadata(item));
                }
                state.Favorites = next;
                try { Save(); }
                catch { state.Favorites = previous; throw; }
                if (removing) { cleanupPending = true; nextCleanupTry = UtcNow; }
            }
            Notify();
        }

        // Must be called under sync, before reserving activeCache for the action.
        Candidate LibraryCandidate(string id)
        {
            if (!LibraryId(id)) throw new IOException("无效的壁纸编号。");
            var favorite = state.Favorites.FirstOrDefault(i => i.Id == id);
            var history = state.Choices.FirstOrDefault(i => i.Id == id);
            if (favorite == null && history == null) throw new IOException("找不到这条本机记录。");
            var item = favorite != null ? LibraryMetadata(favorite) : HistoryMetadata(history);
            item.CachePath = OwnedCachePath(id, Path.Combine(cache, id));
            item.ProjectPath = Path.Combine(item.CachePath, "project.json");
            if (!File.Exists(item.ProjectPath)) throw new IOException("完整壁纸已不在本机缓存中。");
            return item;
        }

        internal bool HasLibraryCache(string id)
        {
            // A display hint only. Both commands run VerifyCandidate again.
            return LibraryId(id) && File.Exists(Path.Combine(cache, id, "project.json"));
        }

        internal Task PreviewLibraryAsync(string id) { return PreviewCoreAsync(id, true); }
        internal Task ApplyLibraryAsync(string id) { return ApplyCoreAsync(id, true); }
    }
}
