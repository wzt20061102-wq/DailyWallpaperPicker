// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        // Session-local so a restart or explicit retry can pick up an engine update.
        readonly HashSet<string> incompatibleItems=new HashSet<string>(StringComparer.Ordinal);
        const string CompatibilityNotice="部分壁纸与当前版本不兼容。请更新 Wallpaper Engine 后重试，或换一张。";

        string CheckCompatibility(string project)
        {
            WallpaperCompatibility.EnsureSupported(Path.GetFullPath(project),config.WallpaperExe);
            return project;
        }

        // A startup probe may only revoke readiness. Never trust paths in state.json
        // or skip the full cache and safety checks when restoring a card.
        void CheckSavedCompatibility()
        {
            var ids=state.Candidates.Concat(state.PreparedCandidates).Concat(state.Reserves)
                .Where(c=>c!=null&&!c.SafetyBlocked&&(c.Ready||c.Stage==DownloadStage.Incompatible)&&LibraryId(c.Id))
                .Select(c=>c.Id).Distinct().ToArray();
            foreach(var id in ids)
            {
                try
                {
                    string directory=OwnedCachePath(id,Path.Combine(cache,id));
                    CheckCompatibility(Path.Combine(directory,"project.json"));
                }
                catch(WallpaperCompatibilityException ex) { RecordIncompatibility(id,ex,true); }
                catch(Exception ex)
                {
                    // Invalid or absent files are handled by the normal verification path.
                    LogSafely("COMPATIBILITY probe deferred id="+id+" "+ex.GetType().Name);
                }
            }
        }

        void RecordIncompatibility(string id,WallpaperCompatibilityException error,bool startup=false)
        {
            lock(sync)
            {
                incompatibleItems.Add(id);
                bool changed=state.Reserves.RemoveAll(c=>c.Id==id)>0;
                foreach(var c in state.Candidates.Concat(state.PreparedCandidates))
                {
                    if(c==null||c.Id!=id||(startup&&c.SafetyBlocked))continue;
                    if(!c.Ready&&!c.SafetyBlocked&&c.Stage==DownloadStage.Incompatible&&c.Error==error.Message)continue;
                    c.Ready=false;
                    c.SafetyBlocked=false;
                    c.Stage=DownloadStage.Incompatible;
                    c.Status="Wallpaper Engine 版本不兼容";
                    c.Error=error.Message;
                    c.CachePath=Path.Combine(cache,id);
                    c.ProjectPath=Path.Combine(c.CachePath,"project.json");
                    changed=true;
                }
                if(state.Candidates.Any(c=>c!=null&&c.Id==id&&c.Stage==DownloadStage.Incompatible))
                {
                    state.MessageSeverity=MessageSeverity.Info;
                    state.Message=CompatibilityNotice;
                }
                if(changed)try { Save(); }
                catch(Exception ex) { LogSafely("STATE SAVE ERROR "+ex.Message); }
            }
            LogSafely("INCOMPATIBLE id="+id+" "+error.Message);
        }

        // Caller holds sync. A known mismatch can be replaced by a reserve, but
        // waiting for an engine update must not stall preparation of other cards.
        bool DownloadSettled(Candidate c)
        {
            return c.Ready&&File.Exists(c.ProjectPath)||
                c.Stage==DownloadStage.Incompatible&&incompatibleItems.Contains(c.Id);
        }
    }
}
