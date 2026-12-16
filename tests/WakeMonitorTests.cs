// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        // Inject Windows event codes and both clocks without creating a window or touching power settings.
        static void WakeMonitorTests(List<TestResult> results)
        {
            const int Display = 0x8013, Suspend = 4, Automatic = 18, Interactive = 7;
            Func<List<string>, WakeMonitor> create = calls => new WakeMonitor(
                token => { calls.Add("observe"); return Task.FromResult(0); },
                (reason, token) => { calls.Add(reason); return Task.FromResult(0); },
                message => calls.Add("error"));

            Check(results, "wake_startup_dim_and_busy_dispatcher_do_not_recover", delegate
            {
                var calls = new List<string>();
                using (var monitor = create(calls))
                {
                    monitor.PowerEvent(Display, 1, 100);
                    monitor.PollAsync(1000, 1000).GetAwaiter().GetResult();
                    monitor.PowerEvent(Display, 2, 3000);
                    monitor.PowerEvent(Display, 1, 4000);
                    monitor.PollAsync(180999, 180999).GetAwaiter().GetResult();
                    Require(calls.SequenceEqual(new[] { "observe" }), "Initial state or dimming triggered recovery.");
                    monitor.PollAsync(181000, 181000).GetAwaiter().GetResult();
                    Require(calls.SequenceEqual(new[] { "observe", "observe" }), "Expected one observation per three minutes.");
                }
                return calls;
            });

            Check(results, "wake_waits_for_lit_display_and_coalesces_resume_messages", delegate
            {
                var calls = new List<string>();
                using (var monitor = create(calls))
                {
                    monitor.PowerEvent(Display, 0, 100);
                    monitor.PowerEvent(Suspend, 0, 200);
                    monitor.PowerEvent(Automatic, 0, 50000);
                    monitor.PollAsync(90000, 10000).GetAwaiter().GetResult();
                    monitor.PowerEvent(Display, 1, 91000);
                    monitor.PowerEvent(Interactive, 0, 92000);
                    monitor.PollAsync(95999, 15999).GetAwaiter().GetResult();
                    Require(calls.Count == 0, "Recovery ran while the screen was off or before the engine settled.");
                    monitor.PollAsync(96000, 16000).GetAwaiter().GetResult();
                    monitor.PowerEvent(Automatic, 0, 98000);
                    monitor.PollAsync(110000, 30000).GetAwaiter().GetResult();
                    Require(calls.SequenceEqual(new[] { "display-on" }), "The same wake ran more than once.");
                    monitor.PowerEvent(Suspend, 0, 110100);
                    monitor.PowerEvent(Automatic, 0, 115000);
                    monitor.PollAsync(120000, 35000).GetAwaiter().GetResult();
                    Require(calls.SequenceEqual(new[] { "display-on", "resume" }), "A new suspend must reset deduplication.");
                }
                return calls;
            });

            Check(results, "wake_sleep_clock_gap_recovers_if_broadcast_was_missed", delegate
            {
                var calls = new List<string>();
                using (var monitor = create(calls))
                {
                    monitor.PollAsync(1000, 500).GetAwaiter().GetResult();
                    monitor.PollAsync(300000, 2500).GetAwaiter().GetResult();
                    Require(calls.Count == 1, "A routine observation overwrote the pre-sleep state.");
                    monitor.PollAsync(305000, 7500).GetAwaiter().GetResult();
                    monitor.PollAsync(325000, 27500).GetAwaiter().GetResult();
                    Require(calls.SequenceEqual(new[] { "observe", "sleep-gap" }), "Missing or repeated gap recovery.");
                }
                return calls;
            });

            Check(results, "wake_new_suspend_and_exit_invalidate_pending_work", delegate
            {
                var calls = new List<string>();
                using (var monitor = create(calls))
                {
                    monitor.PowerEvent(Automatic, 0, 100);
                    monitor.PowerEvent(Display, 0, 300);
                    monitor.PollAsync(6000, 6000).GetAwaiter().GetResult();
                    monitor.PowerEvent(Display, 1, 6100);
                    monitor.PowerEvent(Suspend, 0, 6200);
                    monitor.PollAsync(12000, 12000).GetAwaiter().GetResult();
                    monitor.PowerEvent(Interactive, 0, 12500);
                    monitor.Dispose();
                    monitor.PowerEvent(Automatic, 0, 14000);
                    monitor.PollAsync(20000, 15000).GetAwaiter().GetResult();
                    Require(calls.Count == 0, "Stale or post-exit callbacks must be suppressed.");
                }
                return new { callbacks = calls.Count };
            });

            Check(results, "wake_cancels_inflight_work_and_serializes_callbacks", delegate
            {
                var observed = new TaskCompletionSource<int>();
                var recovered = new TaskCompletionSource<int>();
                CancellationToken observation = CancellationToken.None, recovery = CancellationToken.None;
                using (var monitor = new WakeMonitor(
                    token => { observation = token; return observed.Task; },
                    (reason, token) => { recovery = token; return recovered.Task; },
                    message => { throw new InvalidOperationException(message); }))
                {
                    Task first = monitor.PollAsync(0, 0);
                    monitor.PowerEvent(Display, 0, 500);
                    Require(observation.IsCancellationRequested, "A late observation could overwrite the trusted state.");
                    monitor.PowerEvent(Display, 1, 1000);
                    Task busy = monitor.PollAsync(6000, 6000);
                    Require(busy.Status == TaskStatus.RanToCompletion && !recovery.CanBeCanceled,
                        "Recovery overlapped an unfinished observation.");
                    observed.SetResult(0);
                    Require(first.Wait(2000), "Cancelled observation did not complete.");
                    Task second = monitor.PollAsync(7000, 7000);
                    monitor.Dispose();
                    Require(recovery.IsCancellationRequested, "Exit did not cancel the in-flight recovery.");
                    recovered.SetResult(0);
                    Require(second.Wait(2000), "Cancelled recovery did not complete.");
                }
                return new { serialized = true, cancelled = true };
            });
        }
    }
}
