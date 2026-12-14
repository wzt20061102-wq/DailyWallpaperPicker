// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        int settingsEpoch, preparingEpoch;
        internal string ReminderText { get { lock(sync)return config.ReminderTime; } }
        internal string DueBatch() { return Schedule.ForTime(UtcNow,ReminderText,0); }
        internal string PreparationBatch()
        {
            lock(sync)
            {
                DateTime now=UtcNow;
                string target=Schedule.ForTime(now,config.ReminderTime,Math.Min(240,config.LeadMinutes+state.ExtraLeadMinutes));
                // A fast batch can reduce tomorrow's lead. Do not regress to the
                // previous day while the already prepared batch awaits its reminder.
                if(state.PreparedBatchId==state.TimingBatch&&state.TimingBatch==state.LastTimedBatch&&
                    String.CompareOrdinal(state.PreparedBatchId,target)>0&&
                    state.PreparedBatchId==Schedule.ForTime(now,config.ReminderTime,240))return state.PreparedBatchId;
                return target;
            }
        }
        internal PickerConfig GetSettings()
        {
            lock(sync)return Json.Decode<PickerConfig>(Json.Encode(config));
        }
        internal RecommendationPreferences GetFilters() { return ReadPreferences(data); }

        static void ValidateSettings(PickerConfig value)
        {
            if(value==null)throw new IOException("请检查本地设置文件。");
            Schedule.ForTime(DateTime.UtcNow,value.ReminderTime,0);
            if(value.LeadMinutes<10||value.LeadMinutes>240||value.ReserveCount<0||value.ReserveCount>3||
                value.MaxSizeMB<1||value.MaxSizeMB>300||value.RetainCount<1||value.RetainCount>50)
                throw new ArgumentException("请检查提前分钟数、备用数量、单张大小与历史保留数量。");
        }

        internal void SaveSettings(PickerConfig value,RecommendationPreferences filters)
        {
            ValidateSettings(value);
            if(filters==null||System.Text.Encoding.UTF8.GetByteCount(Json.Encode(filters))>64*1024)
                throw new ArgumentException("排除规则过长，请缩短后保存。");
            lock(sync)
            {
                if(acting||disliking)throw new InvalidOperationException("正在处理壁纸，请稍后保存。");
                var copy=GetSettings();
                copy.ReminderTime=value.ReminderTime;
                copy.LeadMinutes=value.LeadMinutes;
                copy.ReserveCount=value.ReserveCount;
                copy.VisualRanking=value.VisualRanking;
                copy.MaxSizeMB=value.MaxSizeMB;
                copy.RetainCount=value.RetainCount;
                string conf=Path.Combine(data,"config.json"), rules=Path.Combine(data,"preferences.json");
                Json.Write(conf,copy);
                try { Json.Write(rules,filters); }
                catch { Json.Write(conf,config); throw; }

                if(config.LeadMinutes!=copy.LeadMinutes||config.ReminderTime!=copy.ReminderTime)
                {
                    state.ExtraLeadMinutes=0;
                    state.TimingBatch=null;
                }
                config=copy;
                settingsEpoch++;
                nextTry=DateTime.MinValue;
                nextReserveTry=UtcNow.AddMinutes(2);
                Predicate<Candidate> excluded=x=>!filters.Allows(x)||x.FileSize>MaxBytes;
                state.Candidates.RemoveAll(excluded);
                if(!Object.ReferenceEquals(state.Candidates,state.PreparedCandidates))state.PreparedCandidates.RemoveAll(excluded);
                state.Reserves=state.Reserves.Where(x=>filters.Allows(x)&&Eligible(x,MaxBytes)).Take(config.ReserveCount).ToList();
                cleanupPending=true;
                nextCleanupTry=UtcNow;
                state.Message="已保存设置。每天 "+ReminderText+" 提醒。";
                state.MessageSeverity=MessageSeverity.Info;
                try { Save(); }
                catch(Exception ex)
                {
                    state.Message="设置已保存，候选记录写入失败，下次启动时会按新规则重新筛选。";
                    state.MessageSeverity=MessageSeverity.Error;
                    LogSafely("Settings saved, state save deferred "+ex.GetType().Name);
                }
            }
            Notify();
        }

        long MaxBytes { get { return (long)config.MaxSizeMB*1024*1024; } }

        // Record a display only when a ready card is actually rendered in a visible window.
        internal void MarkDisplayed(string batch,string[] readyIds)
        {
            lock(sync)
            {
                if(batch==null||batch!=state.BatchId||readyIds==null)return;
                var additions=state.Candidates.Where(c=>c.Ready&&readyIds.Contains(c.Id)&&
                    !state.Seen.Any(x=>x.Id==c.Id&&x.Date==batch)).Select(c=>new Shown {Id=c.Id,Date=batch}).ToList();
                if(additions.Count==0)return;
                state.Seen.AddRange(additions);
                try { Save(); }
                catch(IOException) { state.Seen.RemoveAll(additions.Contains); LogSafely("Could not save displayed candidates."); }
                catch(UnauthorizedAccessException) { state.Seen.RemoveAll(additions.Contains); }
            }
        }

        // Adapt only for batches observed during their preparation window. A late
        // first launch must not move tomorrow's downloads several hours earlier.
        void MeasureArrival(string batch,bool fallback)
        {
            lock(sync)
            {
                if(batch==state.LastTimedBatch||state.TimingBatch!=batch)return;
                var list=ForBatch(batch);
                if(list==null||list.Count!=3||list.Any(c=>!c.Ready))return;
                DateTime due=DateTime.ParseExact(batch+" "+ReminderText,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
                var margin=(due-Schedule.Beijing(UtcNow)).TotalMinutes;
                int delta=fallback||margin<0?30:margin<5?15:margin>30?-15:0;
                state.ExtraLeadMinutes=Math.Max(0,Math.Min(240-config.LeadMinutes,state.ExtraLeadMinutes+delta));
                state.LastTimedBatch=batch;
            }
        }
    }
}
