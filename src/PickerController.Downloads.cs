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
        async Task DownloadCandidatesAsync(List<Candidate> items,string batch,bool currentBatch)
        {
            SteamPreparationWaitingException connectionWait=null;
            bool reconnect=false;
            bool safetyFailed=false;
            Candidate[] work;
            lock(sync)work=items.ToArray();
            foreach(var c in work)
            {
                if(!IsPreparationCurrent(batch,currentBatch))return;
                lock(sync)
                {
                    var active=ForBatch(batch);
                    if(active==null||!feedbackStore.Read().Allows(c)||!active.Any(x=>x.Id==c.Id)||DownloadSettled(c))continue;
                }
                try
                {
                    await Thumbnail(c,batch,currentBatch).ConfigureAwait(false);
                    if(!IsPreparationCurrent(batch,currentBatch))return;
                    string cached=Path.Combine(cache,c.Id);
                    string project;
                    project=null;
                    bool corrupt=false;
                    if(Directory.Exists(cached))try
                    {
                        project=await Task.Run(()=>CacheStore.Verify(cached)).ConfigureAwait(false);
                    }
                    catch(WallpaperSafetyException) { throw; }
                    catch(IOException)
                    {
                        corrupt=true;
                    }
                    if(corrupt)
                    {
                        string current=await wallpaper.GetCurrent().ConfigureAwait(false);
                        if(!IsPreparationCurrent(batch,currentBatch))return;
                        if(!wallpaper.CanSafelyClean)throw new IOException("未取得当前壁纸的可靠结果，暂缓修复缓存。");
                        await QuarantineCorruptCacheAsync(cached,c.Id,current).ConfigureAwait(false);
                    }
                    if(project==null)
                    {
                        // Finish restoring later local copies even when a prior
                        // card needs Steam. One connection probe per pass is enough.
                        if(connectionWait!=null)throw connectionWait;
                        Update(batch,c.Id,x=>
                        {
                            x.Ready=false;
                            x.SafetyBlocked=false;
                            x.Stage=DownloadStage.Downloading;
                            x.Status="正在下载完整壁纸";
                            x.Error=null;
                        });
                        var reply=await CallPreparationSteamAsync(batch,currentBatch,"download",new
                        {
                            id=c.Id,maxBytes=MaxBytes
                        },p=>Update(batch,c.Id,x=>
                        {
                            x.Downloaded=p.downloaded;
                            x.Total=p.total;
                            x.Stage=DownloadStage.Downloading;
                            x.Status="正在下载完整壁纸";
                        })).ConfigureAwait(false);
                        ValidateDownloadReply(reply,c.Id);
                        if(!IsPreparationCurrent(batch,currentBatch))return;
                        Update(batch,c.Id,x=>
                        {
                            x.Stage=DownloadStage.Verifying;
                            x.Status="正在检查壁纸安全";
                        });
                        project=await ImportCacheAsync(reply.installPath,c.Id).ConfigureAwait(false);
                    }
                    else project=await VerifySafeCacheAsync(cached).ConfigureAwait(false);
                    if(!IsPreparationCurrent(batch,currentBatch))return;
                    Update(batch,c.Id,x=>SetReady(x,project));
                    LogSafely("READY batch="+batch+" id="+c.Id+" "+project);
                }
                catch(OperationCanceledException)
                {
                    throw;
                }
                catch(SteamPreparationWaitingException ex)
                {
                    Update(batch,c.Id,x=>
                    {
                        x.Stage=DownloadStage.Pending;
                        x.Status="等待 Steam 连接";
                        x.Error=null;
                    });
                    connectionWait=ex;
                }
                catch(PreparationSupersededException) { throw; }
                catch(WallpaperCompatibilityException ex)
                {
                    RecordIncompatibility(c.Id,ex);
                    Notify();
                }
                catch(Exception ex)
                {
                    var steamError=ex as SteamWorkerException;
                    int? result=steamError==null?null:steamError.EResult;
                    reconnect|=result==3||result==21;
                    bool blocked=ex is WallpaperSafetyException;
                    safetyFailed|=blocked;
                    Update(batch,c.Id,x=>
                    {
                        x.Ready=false;
                        x.Stage=DownloadStage.Failed;
                        x.SafetyBlocked=blocked;
                        x.Status=blocked?"壁纸未通过安全检查":"暂未下载完成";
                        x.Error=result.HasValue?SteamDownloadMessage(result.Value):Friendly(ex);
                    });
                    LogSafely("CANDIDATE ERROR "+c.Id+" "+ex.Message);
                }
            }
            if(!IsPreparationCurrent(batch,currentBatch))return;
            if(connectionWait!=null)throw connectionWait;
            lock(sync)
            {
                PromoteIfDue();
                MeasureArrival(batch,false);
                if(state.BatchId==batch)
                {
                    state.MessageSeverity=state.Candidates.All(x=>x.Ready)?MessageSeverity.Routine:safetyFailed?MessageSeverity.Error:MessageSeverity.Info;
                    state.Message=state.Candidates.All(x=>x.Ready)?"三张都已准备好。选一张喜欢的，或保持现在。":
                        safetyFailed?"部分壁纸未通过安全检查。":
                        state.Candidates.Any(c=>c.Stage==DownloadStage.Incompatible)?CompatibilityNotice:
                        "部分壁纸仍在等待下载，可先选已就绪的壁纸。";
                }
                Save();
            }
            if(work.All(x=>x.Ready))
            {
                try
                {
                    await Cleanup().ConfigureAwait(false);
                }
                catch(Exception ex)
                {
                    DeferCleanup(ex);
                }
            }
            else lock(sync)
            {
                if(work.Any(c=>!DownloadSettled(c)))
                {
                    DateTime retry=UtcNow.AddSeconds(reconnect?45:300);
                    if(nextTry==DateTime.MinValue||retry<nextTry)nextTry=retry;
                }
            }
            Notify();
        }
        static string SteamDownloadMessage(int result)
        {
            switch(result)
            {
                case 2: return "Steam 暂未下载成功，稍后自动重试。";
                case 3: return "Steam 连接中断，稍后自动重试。";
                case 10: return "Steam 正忙，稍后自动重试。";
                case 16: return "Steam 下载超时，稍后自动重试。";
                case 20: return "Steam 下载服务暂时不可用，稍后自动重试。";
                case 21: return "Steam 尚未登录，稍后自动重试。";
                default: return "Steam 未能完成下载（代码 "+result+"）。";
            }
        }
        internal static void ValidateDownloadReply(WorkerReply reply,string expectedId)
        {
            if(reply==null||!reply.ok||reply.id!=expectedId||!reply.appId.HasValue||reply.appId.Value!=431960)throw new IOException("Steam 下载结果与本次壁纸不一致，已停止。");
            if(!reply.subscribedBefore.HasValue||!reply.subscribedAfter.HasValue)throw new IOException("Steam 未返回完整订阅校验结果，已停止。");
            if(reply.subscribedBefore.Value!=reply.subscribedAfter.Value)throw new IOException("Steam 订阅状态发生异常变化，已停止。");
            if(String.IsNullOrWhiteSpace(reply.installPath))throw new IOException("Steam 未返回完整壁纸位置，已停止。");
        }
    }
}
