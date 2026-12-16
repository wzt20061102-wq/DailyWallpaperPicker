// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public partial class PickerController
    {
        readonly SemaphoreSlim reserveGate=new SemaphoreSlim(1,1);
        DateTime nextReserveTry;
        int reserveRevision;
        string reserveImport;
        int reservePool;

        bool IsFresh(Candidate c,string oldest)
        {
            return !incompatibleItems.Contains(c.Id)
                &&!state.Candidates.Concat(state.PreparedCandidates).Concat(state.Reserves).Any(x=>x.Id==c.Id)
                &&!state.Choices.Any(x=>x.Id==c.Id)&&!state.Favorites.Any(x=>x.Id==c.Id)
                &&!state.Seen.Any(x=>x.Id==c.Id&&String.CompareOrdinal(x.Date,oldest)>=0);
        }

        // Only opportunistically use an already running client. Leave the normal
        // queue alone near the next preparation window. At most one extra per pass.
        async Task RefillReserveAsync(string batch,RecommendationPreferences filters,RecommendationFeedback feedback)
        {
            string pool;
            lock(sync)
            {
                if(state.Reserves.Count>=config.ReserveCount||UtcNow<nextReserveTry||batch!=DueBatch()||
                    batch!=Schedule.ForTime(UtcNow,config.ReminderTime,config.LeadMinutes+state.ExtraLeadMinutes+30))return;
                nextReserveTry=UtcNow.AddMinutes(10);
                pool=new[]{"popular","newest","classic"}[reservePool++%3];
            }
            try
            {
                if(!canRefill())return;
                var query=await CallPreparationSteamAsync(batch,false,"query",new {pool=pool,limit=50,page=1},null).ConfigureAwait(false);
                Candidate c;
                lock(sync)
                {
                    string oldest=Schedule.Beijing(UtcNow).AddDays(-90).ToString("yyyy-MM-dd");
                    c=(query.items??new List<Candidate>()).Where(x=>Eligible(x,MaxBytes)&&filters.Allows(x)&&feedback.Allows(x)&&IsFresh(x,oldest))
                        .OrderBy(feedback.Penalty).ThenBy(x=>x.FileSize).FirstOrDefault();
                    if(c==null||disliking||acting||!IsPreparationCurrent(batch))return;
                    c.Pool=pool;
                    reserveImport=c.Id;
                }
                c.ThumbnailPath=null;
                c.Total=c.FileSize;
                await PrepareCoverAsync(c,batch,false).ConfigureAwait(false);
                if(!IsPreparationCurrent(batch))return;
                string project;
                string cached=OwnedCachePath(c.Id,Path.Combine(cache,c.Id));
                if(Directory.Exists(cached))project=await VerifySafeCacheAsync(cached).ConfigureAwait(false);
                else
                {
                    var reply=await CallPreparationSteamAsync(batch,false,"download",new {id=c.Id,maxBytes=MaxBytes},null).ConfigureAwait(false);
                    ValidateDownloadReply(reply,c.Id);
                    if(!IsPreparationCurrent(batch))return;
                    project=await ImportCacheAsync(reply.installPath,c.Id).ConfigureAwait(false);
                }
                lock(sync)
                {
                    if(!IsPreparationCurrent(batch)||state.Reserves.Count>=config.ReserveCount||!feedbackStore.Read().Allows(c)||
                        !IsFresh(c,Schedule.Beijing(UtcNow).AddDays(-90).ToString("yyyy-MM-dd")))return;
                    SetReady(c,project);
                    state.Reserves.Add(c);
                    Save();
                    nextReserveTry=UtcNow.AddMinutes(2);
                    LogSafely("RESERVE ready count="+state.Reserves.Count);
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(WallpaperCompatibilityException ex)
            {
                if(reserveImport!=null)RecordIncompatibility(reserveImport,ex);
            }
            catch(Exception ex) { LogSafely("RESERVE deferred "+ex.GetType().Name); }
            finally { lock(sync)reserveImport=null; }
        }

        static void SetReady(Candidate c,string project)
        {
            c.ProjectPath=project;
            c.CachePath=Path.GetDirectoryName(project);
            c.Stage=DownloadStage.Ready;
            c.Error=null;
            c.Status="已就绪";
            c.SafetyBlocked=false;
            c.Ready=true;
            c.Downloaded=c.Total;
        }

        // Let an explicit retry recheck the local copy before replacing the card.
        bool NeedsReserve(Candidate c)
        {
            if(c.Stage==DownloadStage.Incompatible)return incompatibleItems.Contains(c.Id);
            return !c.Ready||!File.Exists(c.ProjectPath);
        }

        // Called independently of the query gate. A long Steam request must not
        // prevent a local, verified replacement at the reminder deadline.
        async Task CheckDeadlineAsync()
        {
            string batch;
            lock(sync)
            {
                if(state.Paused||acting||disliking||state.Reserves.Count==0)return;
                PromoteIfDue();
                batch=Schedule.ForTime(UtcNow,config.ReminderTime,5);
                if(batch!=PreparationBatch())return;
                var items=ForBatch(batch);
                if(items!=null&&items.Count==3&&!items.Any(NeedsReserve))return;
            }
            if(!await reserveGate.WaitAsync(0,cancellation).ConfigureAwait(false))return;
            try { await UseReservesAsync(batch,null).ConfigureAwait(false); }
            catch(OperationCanceledException) { throw; }
            catch(Exception ex) { LogSafely("RESERVE fill deferred "+ex.GetType().Name); }
            finally { reserveGate.Release(); }
        }

        async Task<bool> UseReservesAsync(string batch,string replaceId)
        {
            bool manual=replaceId!=null;
            bool changed=false;
            Candidate[] candidates;
            int epoch;
            lock(sync)
            {
                epoch=settingsEpoch;
                candidates=state.Reserves.ToArray();
            }
            if(candidates.Length==0)return false;
            var filters=ReadPreferences(data);
            foreach(var c in candidates)
            {
                lock(sync)
                {
                    if(state.Paused||acting||(!manual&&disliking)||epoch!=settingsEpoch)return changed;
                    var missing=ForBatch(batch);
                    if(!manual&&missing!=null&&missing.Count==3&&!missing.Any(NeedsReserve))return changed;
                    if(!Eligible(c,MaxBytes)||!filters.Allows(c)||!feedbackStore.Read().Allows(c))
                    {
                        state.Reserves.Remove(c);
                        Save();
                        continue;
                    }
                }
                string project;
                try
                {
                    string expected=OwnedCachePath(c.Id,Path.Combine(cache,c.Id));
                    project=await VerifySafeCacheAsync(expected).ConfigureAwait(false);
                }
                catch(OperationCanceledException) { throw; }
                catch(WallpaperCompatibilityException ex)
                {
                    RecordIncompatibility(c.Id,ex);
                    continue;
                }
                catch(Exception ex)
                {
                    lock(sync)
                    {
                        state.Reserves.Remove(c);
                        Save();
                        LogSafely("RESERVE verification failed "+ex.GetType().Name);
                    }
                    continue;
                }
                lock(sync)
                {
                    if(state.Paused||acting||(!manual&&disliking)||!state.Reserves.Contains(c)||epoch!=settingsEpoch||
                        (manual?batch!=DueBatch():(batch!=PreparationBatch()||batch!=Schedule.ForTime(UtcNow,config.ReminderTime,5))))return changed;
                    PromoteIfDue();
                    var items=ForBatch(batch);
                    if(items==null)
                    {
                        if(manual||batch!=PreparationBatch())return changed;
                        state.PreparedBatchId=batch;
                        state.PreparedCandidates=items=new List<Candidate>();
                    }
                    if(!feedbackStore.Read().Allows(c)||state.Candidates.Concat(state.PreparedCandidates).Any(x=>x.Id==c.Id))continue;
                    var replace=items.FirstOrDefault(x=>manual?x.Id==replaceId:NeedsReserve(x));
                    if(replace==null&&(manual||items.Count>=3))return changed;
                    string pool=replace!=null?replace.Pool:new[]{"popular","newest","classic"}.First(x=>!items.Any(y=>y.Pool==x));
                    c.Pool=pool;
                    c.FromReserve=true;
                    SetReady(c,project);
                    if(replace==null)items.Add(c);
                    else items[items.IndexOf(replace)]=c;
                    state.Reserves.Remove(c);
                    reserveRevision++;
                    if(batch==state.BatchId)
                    {
                        if(state.PreparedBatchId==batch)state.PreparedCandidates=items;
                        state.MessageSeverity=MessageSeverity.Info;
                        state.Message=manual?"已换一张，偏好保持不变。":"已用通过检查的备用壁纸补位。";
                    }
                    cleanupPending=true;
                    nextCleanupTry=UtcNow.AddMinutes(1);
                    MeasureArrival(batch,true);
                    Save();
                    changed=true;
                }
                Notify();
                if(manual)break;
            }
            return changed;
        }

        public async Task SwapAsync(string itemId)
        {
            string batch;
            lock(sync)
            {
                batch=state.BatchId;
                if(state.Paused)throw new InvalidOperationException("请先恢复每日推荐。");
                if(acting||disliking||batch!=DueBatch()||!state.Candidates.Any(c=>c.Id==itemId))
                    throw new InvalidOperationException("候选已变化或正在处理，请稍后再试。");
                disliking=true;
            }
            try
            {
                await reserveGate.WaitAsync(cancellation).ConfigureAwait(false);
                try { if(await UseReservesAsync(batch,itemId).ConfigureAwait(false))return; }
                finally { reserveGate.Release(); }
                await recommendationGate.WaitAsync(cancellation).ConfigureAwait(false);
                try
                {
                    if(!IsPreparationCurrent(batch,true))return;
                    await PrepareBatch(batch,ReadPreferences(data),ReadFeedback(data),true,itemId).ConfigureAwait(false);
                }
                finally { recommendationGate.Release(); }
            }
            finally
            {
                lock(sync)disliking=false;
                Notify();
            }
        }
    }
}
