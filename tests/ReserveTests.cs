// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        static void RunReserveTests(List<TestResult> results,string fixtureRoot)
        {
            foreach(string mode in new[]{"missing","malformed"})
            {
                Check(results,"optional_seed_file_"+mode+"_does_not_block_first_batch",delegate
                {
                    using(var f=new SteamPreparationFixture(fixtureRoot,"seed-"+mode,SteamPreparationTime(15,10,0),
                        (s,path)=>s.SeedImported=false))
                    {
                        string path=Path.Combine(f.Controller.DataDirectory,"we","config.json");
                        if(mode=="missing")File.Delete(path);
                        else File.WriteAllText(path,"{invalid");
                        f.Online=true;
                        f.Tick();
                        f.AssertReady();
                        f.AssertIsolated();
                        Require(f.QueryCalls==3&&f.Controller.State.SeedImported,"First batch waited for unavailable optional preferences.");
                        return new {mode,ready=3};
                    }
                });
            }
            Check(results,"early_completion_reduces_only_tomorrows_lead",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"quick",SteamPreparationTime(13,30,0),
                    (s,p)=>s.ExtraLeadMinutes=30))
                {
                    f.Online=true;
                    f.Tick();
                    var ctl=f.Controller;
                    var state=ctl.State;
                    Require(state.ExtraLeadMinutes==15&&state.PreparedCandidates.Count==3,"Early completion not observed.");
                    Require(ctl.PreparationBatch()==state.PreparedBatchId&&ctl.PreparationBatch()!=ctl.DueBatch(),"Target rolled back after early completion.");
                    var restart=new PickerController(ctl.DataDirectory,()=>f.Now);
                    Require(restart.PreparationBatch()==state.PreparedBatchId,"Restart lost the upcoming ready batch.");
                    f.AssertIsolated();
                    return new {extra=15};
                }
            });
            Check(results,"optional_cover_backoff_allows_reserve_refill",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"spare-cover",SteamPreparationTime(15,10,0),
                    (s,p)=>{
                        s.Candidates=SteamPreparationCards(p,true).Select(x=>{x.Id="94"+x.Id;return x;}).ToList();
                        s.Candidates[0].PreviewUrl="invalid-scheme";
                    }))
                {
                    f.Online=true;
                    f.Tick();
                    f.Now=f.Now.AddMinutes(2);
                    f.Tick();
                    Require(f.Controller.State.Reserves.Count==1&&f.Controller.State.Candidates[0].ThumbnailPath==null,"Bad cover starved the reserve.");
                    f.AssertIsolated();
                    return new {refilled=true};
                }
            });
            Check(results,"schedule_custom_midnight_advance_and_validation",delegate
            {
                DateTime moment=new DateTime(2026,12,31,15,45,0,DateTimeKind.Utc);
                Require(Schedule.ForTime(moment,"00:20",40)=="2027-01-01","Preparation missed the year boundary.");
                Require(Schedule.ForTime(moment,"00:20",0)=="2026-12-31","Early preparation advanced the visible date.");
                using(var f=new SteamPreparationFixture(fixtureRoot,"custom",moment,null))
                {
                    var ctl=f.Controller;
                    var settings=ctl.GetSettings();
                    settings.ReminderTime="00:20";
                    settings.LeadMinutes=40;
                    settings.VisualRanking=false;
                    settings.ReserveCount=1;
                    settings.MaxSizeMB=75;
                    settings.RetainCount=4;
                    var filters=new RecommendationPreferences {ExcludedIds=new[]{"988999"},ExcludedTags=new[]{"Retro"}};
                    ctl.SaveSettings(settings,filters);
                    var restart=new PickerController(ctl.DataDirectory,()=>moment);
                    Require(restart.DueBatch()=="2026-12-31"&&restart.PreparationBatch()=="2027-01-01","Custom schedule lost on restart.");
                    Require(!restart.GetSettings().VisualRanking&&restart.GetSettings().MaxSizeMB==75&&restart.GetFilters().ExcludedIds.Single()=="988999","Settings lost on restart.");
                    settings.ReminderTime="25:60";
                    bool rejected=false;
                    try {ctl.SaveSettings(settings,filters);}catch(ArgumentException){rejected=true;}
                    Require(rejected&&ctl.ReminderText=="00:20","Invalid settings should not replace the last saved time.");
                    return new {midnight=true,persisted=true};
                }
            });
            Check(results,"schedule_late_preparation_adds_headroom_without_early_reminder",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"late",SteamPreparationTime(14,0,0),
                    (s,p)=>s.Candidates=SteamPreparationCards(p,true).Select(x=>{x.Id="98"+x.Id;return x;}).ToList()))
                {
                    f.Online=true;
                    f.DownloadResult=id=>3;
                    f.Tick();
                    Require(f.Controller.State.ExtraLeadMinutes==0&&f.Controller.State.Seen.Count==0,"Pending items were recorded as seen.");
                    f.Now=f.Now.AddMinutes(65);
                    f.DownloadResult=null;
                    f.Tick();
                    f.AssertReady();
                    Require(f.Controller.State.ExtraLeadMinutes==30,"Late completion did not increase tomorrow's lead time.");
                    f.Now=f.Now.AddDays(1).AddMinutes(-95);
                    Require(f.Controller.PreparationBatch()!=f.Controller.DueBatch(),"Adaptive lead did not affect the next date.");
                    f.AssertIsolated();
                    return new {extraMinutes=30};
                }
            });
            Check(results,"reserve_refill_imported_and_verified_before_offline_use",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"refill",SteamPreparationTime(15,4,0),
                    (s,p)=>s.Candidates=SteamPreparationCards(p,true).Select(x=>{x.Id="97"+x.Id;return x;}).ToList()))
                {
                    f.Online=true;
                    for(int n=1;n<=3;n++)
                    {
                        f.Now=f.Now.AddMinutes(2);
                        f.Tick();
                        Require(f.Controller.State.Reserves.Count==n,"Reserve pool did not fill gradually.");
                    }
                    int attempts=f.WorkerCalls;
                    f.Online=false;
                    f.Now=f.Now.AddDays(1).AddMinutes(-13);
                    f.Tick();
                    Require(f.Controller.State.PreparedCandidates.Count==3&&f.Controller.State.Reserves.Count==0,"Missing offline fallback.");
                    Require(f.Controller.State.Candidates.All(c=>!c.FromReserve),"Early fallback replaced the visible day.");
                    f.Now=f.Now.AddMinutes(5);
                    f.Tick();
                    f.AssertReady();
                    Require(f.Controller.State.Candidates.All(c=>c.FromReserve)&&f.WorkerCalls==attempts,"Offline fallback unexpectedly requested Steam.");
                    Require(f.Controller.State.Seen.Count==0,"Unshown items marked seen.");
                    var cards=f.Controller.State.Candidates;
                    f.Controller.MarkDisplayed(f.Controller.State.BatchId,cards.Select(c=>c.Id).ToArray());
                    f.Controller.MarkDisplayed(f.Controller.State.BatchId,cards.Select(c=>c.Id).ToArray());
                    Require(f.Controller.State.Seen.Count==3,"Displayed records were not idempotent.");
                    f.AssertIsolated();
                    return new {fallback=3,confirmedChoices=0};
                }
            });
            Check(results,"swap_keeps_other_cards_and_does_not_train_negative_preferences",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"neutral",SteamPreparationTime(15,20,0),
                    (s,p)=>s.Candidates=SteamPreparationCards(p,true).Select(x=>{x.Id="95"+x.Id;return x;}).ToList()))
                {
                    f.Online=true;
                    string id=f.Controller.State.Candidates[1].Id;
                    f.Controller.SwapAsync(id).GetAwaiter().GetResult();
                    var after=f.Controller.State.Candidates;
                    Require(after[1].Id=="981002"&&after[1].Ready&&after[0].Id=="95981001"&&after[2].Id=="95981003","Neutral swap did not isolate the selected card.");
                    Require(PickerController.ReadFeedback(f.Controller.DataDirectory).Dislikes.Count==0,"Neutral swap recorded a dislike.");
                    f.AssertIsolated();
                    return new {swaps=1,dislikes=0};
                }
            });
            Check(results,"preparation_prioritizes_upcoming_batch_and_holds_backup",delegate
            {
                using(var f=new SteamPreparationFixture(fixtureRoot,"priority",SteamPreparationTime(14,2,0),
                    (s,p)=>{
                        s.Candidates=SteamPreparationCards(null,false).Select(x=>{x.Id="95"+x.Id;return x;}).ToList();
                        var spare=SteamPreparationCards(p,true)[0];
                        spare.Id="994400";
                        s.Reserves.Add(spare);
                    }))
                {
                    f.Online=true;
                    f.Tick();
                    var state=f.Controller.State;
                    Require(f.DownloadCalls==3&&state.PreparedCandidates.Count==3&&state.PreparedCandidates.All(x=>x.Ready),"Old cards blocked upcoming preparation.");
                    Require(state.Reserves.Count==1&&state.Candidates.All(x=>!x.Ready),"Old batch consumed reserves during advance preparation.");
                    var filters=new RecommendationPreferences {ExcludedIds=new[]{"981001","95981001","994400"}};
                    f.Controller.SaveSettings(f.Controller.GetSettings(),filters);
                    state=f.Controller.State;
                    Require(state.Candidates.Count==2&&state.PreparedCandidates.Count==2&&state.Reserves.Count==0,"Excluded cards remained available offline.");
                    f.AssertIsolated();
                    return new {oldDownloads=0,spareConsumed=false};
                }
            });
            Check(results,"reserve_cutover_while_steam_query_is_in_flight",delegate
            {
                DateTime moment=SteamPreparationTime(14,54,0);
                string root=Path.Combine(fixtureRoot,"pending-reserve");
                string source=Path.Combine(root,"source");
                WriteSafetyFixture(source);
                var state=new AppState {BatchId=Schedule.Due(moment),SeedImported=true};
                foreach(var card in SteamPreparationCards(null,true))
                {
                    card.Id="93"+card.Id;
                    CacheStore.Import(source,Path.Combine(root,"cache"),card.Id,1024);
                    state.Reserves.Add(card);
                }
                Json.Write(Path.Combine(root,"state.json"),state);
                Json.Write(Path.Combine(root,"config.json"),new PickerConfig {WallpaperExe="fixture.exe"});
                var reply=new TaskCompletionSource<WorkerReply>();
                int calls=0;
                var ctl=new PickerController(root,()=>moment,(verb,input,progress)=>
                {
                    calls++;
                    return reply.Task;
                },CancellationToken.None,new SteamPreparationBridge());
                var pending=ctl.TickAsync();
                Require(!pending.IsCompleted&&calls==1,"Preparation did not block on query.");
                moment=moment.AddMinutes(2);
                ctl.TickAsync().GetAwaiter().GetResult();
                Require(ctl.State.PreparedCandidates.Count==3&&ctl.State.Reserves.Count==0,"Blocked query held the local reserve gate.");
                reply.SetResult(new WorkerReply {ok=true,items=SteamPreparationCards(null,false)});
                pending.GetAwaiter().GetResult();
                Require(ctl.State.PreparedCandidates.All(x=>x.FromReserve)&&ctl.State.PreparedCandidates.Count==3,"Late query replaced reserve selections.");
                return new {cards=3,pendingQuery=true};
            });
            foreach(string mode in new[]{"blocked","tampered","disliked","neutral","paused","disabled"})
            {
                Check(results,"reserve_"+mode+"_safety_and_feedback_boundaries",delegate
                {
                    string root=Path.Combine(fixtureRoot,"reserve-"+mode);
                    string src=Path.Combine(root,"original");
                    WriteSafetyFixture(src);
                    DateTime now=SteamPreparationTime(15,10,0);
                    var state=new AppState {BatchId=Schedule.Due(now),SeedImported=true};
                    var c=SteamPreparationCards(null,false)[0];
                    c.Id="990011";
                    c.Ready=true;
                    c.CachePath=src;
                    c.ProjectPath=Path.Combine(src,"project.json");
                    string project=CacheStore.Import(src,Path.Combine(root,"cache"),c.Id,1024);
                    if(mode=="tampered")File.AppendAllText(project," ");
                    if(mode=="disliked")new FeedbackStore(root).Record(c,now);
                    if(mode=="paused")state.Paused=true;
                    state.Reserves.Add(c);
                    state.Candidates=SteamPreparationCards(c.ProjectPath,true);
                    if(mode!="neutral")state.Candidates[0].Ready=false;
                    Json.Write(Path.Combine(root,"state.json"),state);
                    Json.Write(Path.Combine(root,"config.json"),new PickerConfig {WallpaperExe="fixture.exe",ReserveCount=mode=="disabled"?0:3});
                    int scans=0;
                    var ctl=new PickerController(root,()=>now,(v,i,p)=>{throw new InvalidOperationException("Unexpected Steam call.");},
                        CancellationToken.None,new SteamPreparationBridge(),b=>Task.FromResult(SteamReadiness.Waiting("offline",TimeSpan.FromSeconds(30))),
                        (path,token)=>{scans++;if(mode=="blocked")throw new WallpaperSafetyException("test refusal");return Task.FromResult(0);});
                    if(mode=="neutral")
                    {
                        ctl.SwapAsync("981001").GetAwaiter().GetResult();
                        Require(ctl.State.Candidates.First().ProjectPath==project&&scans==1,"Swap trusted an unverified path or missed the reserve.");
                        Require(ctl.State.Reserves.Count==0&&PickerController.ReadFeedback(root).Dislikes.Count==0,"Swap retained duplicate or changed preferences.");
                    }
                    else
                    {
                        ctl.TickAsync().GetAwaiter().GetResult();
                        Require(ctl.State.Candidates.All(x=>x.Id!=c.Id),"Unavailable reserve reached the user.");
                        if(mode=="blocked")Require(scans==1,"Refusal test missed the scanner.");
                        if(mode=="paused")Require(ctl.State.Reserves.Count==1&&scans==0,"Paused controller consumed the reserve.");
                    }
                    return new {mode,scans};
                });
            }
        }
    }
}
