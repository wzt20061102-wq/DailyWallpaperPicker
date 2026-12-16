// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DailyWallpaperPicker
{
    // Power notifications, polling and callback completion all run on the WPF dispatcher.
    internal sealed class WakeMonitor : IDisposable
    {
        const int WmPowerBroadcast = 0x0218, PowerSettingChange = 0x8013;
        const int Suspend = 4, ResumeCritical = 6, ResumeSuspend = 7, ResumeAutomatic = 18;
        const int SettleMs = 5000, DuplicateMs = 30000, ObserveMs = 180000;
        static readonly Guid ConsoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr window, ref Guid setting, uint flags);
        [DllImport("user32.dll")]
        static extern bool UnregisterPowerSettingNotification(IntPtr registration);
        [DllImport("kernel32.dll")]
        static extern long GetTickCount64();
        [DllImport("kernel32.dll")]
        static extern bool QueryUnbiasedInterruptTime(out long activeTicks);

        readonly Func<CancellationToken, Task> observe;
        readonly Func<string, CancellationToken, Task> recover;
        readonly Action<string> log;
        DispatcherTimer timer;
        HwndSource source;
        IntPtr registration;
        CancellationTokenSource running;
        bool disposed, suspended, displayOff;
        long? sleepBias;
        long nextObservation, recoverAt, ignoreUntil;
        string pending;

        internal WakeMonitor(Func<CancellationToken, Task> observe, Func<string, CancellationToken, Task> recover, Action<string> log)
        {
            this.observe = observe;
            this.recover = recover;
            this.log = log;
        }

        internal void Start(Window window)
        {
            if (disposed || timer != null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += Tick;
            timer.Start();
            try
            {
                // A hidden top-level HWND receives broadcasts even on a tray-only startup.
                IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
                source = HwndSource.FromHwnd(hwnd);
                source.AddHook(WindowProc);
                Guid setting = ConsoleDisplayState;
                registration = RegisterPowerSettingNotification(hwnd, ref setting, 0);
                if (registration == IntPtr.Zero)
                    log("display notifications unavailable, error=" + Marshal.GetLastWin32Error());
            }
            catch (Exception ex)
            {
                log("power notification setup failed: " + ex.GetType().Name);
            }
        }

        IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WmPowerBroadcast || disposed) return IntPtr.Zero;
            int code = (int)wParam.ToInt64();
            int display = -1;
            if (code == PowerSettingChange)
            {
                // POWERBROADCAST_SETTING is a GUID, byte count, then the setting data.
                if (lParam == IntPtr.Zero || (Guid)Marshal.PtrToStructure(lParam, typeof(Guid)) != ConsoleDisplayState
                    || Marshal.ReadInt32(lParam, 16) != sizeof(int)) return IntPtr.Zero;
                display = Marshal.ReadInt32(lParam, 20);
            }
            PowerEvent(code, display, GetTickCount64());
            return IntPtr.Zero;
        }

        internal void PowerEvent(int code, int display, long now)
        {
            if (disposed) return;
            if (code == Suspend || (code == PowerSettingChange && display == 0))
            {
                if (code == Suspend) suspended = true;
                else displayOff = true;
                pending = null;
                ignoreUntil = 0;
                CancelRunning();
            }
            else if (code == PowerSettingChange && display == 1 && displayOff)
            {
                // Registration reports the initial state too. Only an off -> on edge counts.
                displayOff = false;
                Resume("display-on", now);
            }
            else if (code == ResumeAutomatic || code == ResumeSuspend || code == ResumeCritical)
                Resume("resume", now);
        }

        void Resume(string reason, long now)
        {
            suspended = false;
            // An unattended resume can leave the display off for hours.
            if (displayOff || pending != null || now < ignoreUntil) return;
            pending = reason;
            recoverAt = now + SettleMs;
            if (timer != null) timer.Interval = TimeSpan.FromSeconds(1);
            CancelRunning();
        }

        void CancelRunning()
        {
            if (running == null) return;
            try { running.Cancel(); }
            catch (AggregateException ex) { log("callback cancellation failed: " + ex.GetBaseException().GetType().Name); }
        }

        async void Tick(object sender, EventArgs args)
        {
            if (disposed) return;
            long now = GetTickCount64(), activeTicks;
            long? activeMs = QueryUnbiasedInterruptTime(out activeTicks) ? activeTicks / TimeSpan.TicksPerMillisecond : (long?)null;
            await PollAsync(now, activeMs);
            if (!disposed) timer.Interval = TimeSpan.FromSeconds(pending == null ? 15 : 1);
        }

        internal async Task PollAsync(long now, long? activeMs)
        {
            if (disposed) return;
            // Both clocks advance during a UI stall or screen lock. Only uptime includes sleep.
            if (activeMs.HasValue)
            {
                long bias = now - activeMs.Value;
                if (sleepBias.HasValue && bias - sleepBias.Value >= 3000) Resume("sleep-gap", now);
                sleepBias = Math.Max(sleepBias ?? bias, bias);
            }
            if (suspended || displayOff || running != null) return;
            string reason = pending;
            if (now < (reason == null ? nextObservation : recoverAt)) return;
            pending = null;
            if (reason != null) ignoreUntil = now + DuplicateMs;
            nextObservation = now + ObserveMs;
            using (var work = new CancellationTokenSource())
            {
                running = work;
                try
                {
                    if (reason == null) await observe(work.Token);
                    else await recover(reason, work.Token);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { log((reason ?? "observation") + " failed: " + ex.GetType().Name); }
                finally { running = null; }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= Tick;
            }
            if (registration != IntPtr.Zero) UnregisterPowerSettingNotification(registration);
            if (source != null && !source.IsDisposed) source.RemoveHook(WindowProc);
            CancelRunning();
        }
    }
}
