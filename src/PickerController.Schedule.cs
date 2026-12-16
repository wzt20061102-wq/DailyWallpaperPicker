// Copyright (C) 2026 wzt20061102-wq
// Licensed under GNU GPL v3 only, with the additional Steamworks linking
// permission in LICENSE.STEAMWORKS-EXCEPTION. See LICENSE for full terms.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        public void SetPaused(bool value)
        {
            lock(sync)
            {
                state.Paused=value;
                wakeRevision++;
                observedPlayback=null;
                state.MessageSeverity=MessageSeverity.Info;
                state.Message=value?"每日推荐已暂停；当前壁纸不会改变。":"每天 "+ReminderText+" 提醒，已恢复提前准备。";
                Save();
            }
            Notify();
        }
        public bool ShouldPresent()
        {
            lock(sync)
            {
                if(state.Paused)return false;
                PromoteIfDue();
                string due=DueBatch();
                if(state.BatchId!=due||state.PresentedBatch==due)return false;
                string previous=state.PresentedBatch;
                state.PresentedBatch=due;
                try { Save(); }
                catch
                {
                    // A failed save must not consume the reminder in this process.
                    state.PresentedBatch=previous;
                    throw;
                }
                return true;
            }
        }
        public async Task TickAsync()
        {
            cancellation.ThrowIfCancellationRequested();
            await CheckDeadlineAsync().ConfigureAwait(false);
            await RetryCleanupIfDue().ConfigureAwait(false);
            if(!await recommendationGate.WaitAsync(0,cancellation).ConfigureAwait(false))return;
            string target=PreparationBatch();
            bool started=false;
            try
            {
                lock(sync)
                {
                    if(state.Paused)return;
                    PromoteIfDue();
                    if(preparing||acting||disliking||UtcNow<nextTry)return;
                    preparingEpoch=settingsEpoch;
                    preparing=true;
                    if(target!=state.BatchId)state.TimingBatch=target;
                    started=true;
                }
                nextTry=DateTime.MinValue;
                var preferences=ReadPreferences(data);
                var feedback=ReadFeedback(data);
                string due=DueBatch();
                bool recoveringCover;
                lock(sync)recoveringCover=(ForBatch(target)??new List<Candidate>()).Any(x=>
                {
                    DateTime retry;
                    return !String.IsNullOrEmpty(x.PreviewUrl)&&!File.Exists(x.ThumbnailPath)&&
                        (!thumbnailRetryAfter.TryGetValue(target+"|"+x.Id+"|"+x.PreviewUrl,out retry)||UtcNow>=retry);
                });
                await RecoverThumbnailsAsync(target,false).ConfigureAwait(false);
                bool complete;
                lock(sync)
                {
                    var existing=ForBatch(target);
                    complete=existing!=null&&existing.Count==3&&existing.All(x=>DownloadSettled(x)&&x.FileSize<=MaxBytes&&preferences.Allows(x)&&feedback.Allows(x));
                }
                if(complete)
                {
                    // Do not spend the new batch's preparation window repairing yesterday.
                    if(due!=target)
                    {
                        bool repairCurrent;
                        lock(sync)repairCurrent=state.BatchId==due&&(state.Candidates.Count!=3||
                            state.Candidates.Any(c=>!DownloadSettled(c)||!preferences.Allows(c)||!feedback.Allows(c)));
                        if(repairCurrent)await PrepareBatch(due,preferences,feedback,true).ConfigureAwait(false);
                        await RecoverThumbnailsAsync(due,true).ConfigureAwait(false);
                    }
                    if(!recoveringCover)await RefillReserveAsync(target,preferences,feedback).ConfigureAwait(false);
                    return;
                }
                await PrepareBatch(target,preferences,feedback,false).ConfigureAwait(false);
            }
            catch(PreparationSupersededException)
            {
                // Date or pause changed while Steam was connecting. A later tick owns the new work.
                nextTry=DateTime.MinValue;
            }
            catch(SteamPreparationWaitingException ex)
            {
                lock(sync)
                {
                    if(target==PreparationBatch()&&!state.Paused)
                    {
                        bool changed=state.Message!=ex.Message||state.MessageSeverity!=MessageSeverity.Info;
                        state.MessageSeverity=MessageSeverity.Info;
                        state.Message=ex.Message;
                        if(changed)Save();
                    }
                }
                nextTry=UtcNow.Add(ex.RetryAfter);
                Notify();
            }
            catch(OperationCanceledException)
            {
                if(!cancellation.IsCancellationRequested)throw;
            }
            catch(Exception ex)
            {
                LogSafely("PREPARE ERROR "+ex);
                lock(sync)
                {
                    if(target==PreparationBatch()&&!state.Paused)
                    {
                        state.MessageSeverity=MessageSeverity.Error;
                        state.Message="准备暂未完成："+Friendly(ex)+"；当前壁纸保持不变。";
                        Save();
                    }
                }
                nextTry=UtcNow.AddMinutes(5);
                Notify();
            }
            finally
            {
                try
                {
                    if(started)
                    {
                        lock(sync)
                        {
                            if(preparingEpoch!=settingsEpoch)nextTry=DateTime.MinValue;
                            preparing=false;
                            if(!cancellation.IsCancellationRequested)PromoteIfDue();
                        }
                        Notify();
                    }
                }
                finally
                {
                    recommendationGate.Release();
                }
            }
        }
        public async Task RetryAsync()
        {
            lock(sync)
            {
                incompatibleItems.Clear();
                nextTry=DateTime.MinValue;
            }
            ResetThumbnailRetry();
            await TickAsync();
        }
        void PromoteIfDue()
        {
            string due=DueBatch();
            bool changed=false;
            if(state.BatchId!=due)
            {
                state.BatchId=due;
                state.Candidates=state.PreparedBatchId==due?state.PreparedCandidates:new List<Candidate>();
                state.AppliedId=null;
                state.MessageSeverity=MessageSeverity.Routine;
                state.Message=state.Candidates.Count==3?"选一张喜欢的，或暂时不选。":"正在准备三张候选，当前壁纸保持不变。";
                changed=true;
            }
            else if(state.PreparedBatchId==due&&!Object.ReferenceEquals(state.Candidates,state.PreparedCandidates))
            {
                state.Candidates=state.PreparedCandidates;
                changed=true;
            }
            if(state.PreparedBatchId!=null&&String.CompareOrdinal(state.PreparedBatchId,PreparationBatch())<0&&state.PreparedBatchId!=due)
            {
                state.PreparedBatchId=null;
                state.PreparedCandidates=new List<Candidate>();
                changed=true;
            }
            if(changed)
            {
                if(state.Candidates.Any(c=>c.Stage==DownloadStage.Incompatible))
                {
                    state.MessageSeverity=MessageSeverity.Info;
                    state.Message=CompatibilityNotice;
                }
                cleanupPending=true;
                nextCleanupTry=UtcNow;
                Save();
            }
        }
        List<Candidate> ForBatch(string id)
        {
            if(state.BatchId==id)return state.Candidates;
            if(state.PreparedBatchId==id)return state.PreparedCandidates;
            return null;
        }
        bool IsPreparationCurrent(string batch,bool currentBatch=false)
        {
            cancellation.ThrowIfCancellationRequested();
            lock(sync)return (!preparing||preparingEpoch==settingsEpoch)&&!state.Paused&&(currentBatch?batch==state.BatchId&&batch==DueBatch():batch==PreparationBatch());
        }
        void Update(string batch,string id,Action<Candidate> change)
        {
            lock(sync)
            {
                if(cancellation.IsCancellationRequested||(preparing&&preparingEpoch!=settingsEpoch))return;
                if(batch!=DueBatch()&&batch!=PreparationBatch())return;
                var list=ForBatch(batch);
                if(list==null)return;
                var c=list.Find(x=>x.Id==id);
                if(c==null)return;
                change(c);
                Save();
            }
            Notify();
        }
    }
}
