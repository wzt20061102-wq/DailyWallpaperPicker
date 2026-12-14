// Copyright (C) 2026 wzt20061102-wq
// Licensed under GNU GPL v3 only, with the additional Steamworks linking
// permission in LICENSE.STEAMWORKS-EXCEPTION. See LICENSE for full terms.

using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        private sealed class CardCommandProbe : ICardActions, ICardSelection
        {
            public readonly List<string> Calls = new List<string>();
            public bool ActionsUnavailable { get { return false; } }
            public bool IsDisposed { get { return false; } }
            public void BeginHover(CardView card) { }
            public void EndHover(CardView card, string reason) { }
            public void InvalidatePrepared(string reason) { }
            public void RefreshCards() { }
            public bool CanRestoreFocus(IInputElement focused, IInputElement original) { return false; }
            public Task DislikeAsync(string id) { Calls.Add("dislike " + id); return Task.FromResult(0); }
            public Task ApplyAsync(string id) { Calls.Add("apply " + id); return Task.FromResult(0); }
            public Task PreviewAsync(string id) { Calls.Add("preview " + id); return Task.FromResult(0); }
            public Task SwapAsync(string id) { Calls.Add("swap " + id); return Task.FromResult(0); }
            public void ToggleFavorite(string id) { Calls.Add("star " + id); }
        }

        private static void AddPickerUiTests(List<TestResult> results)
        {
            Check(results, "card_network_and_safety_distinct_from_ready_metadata", delegate
            {
                var item = new Candidate { Id = "880010", Title = "Poster", Stage = DownloadStage.Failed, Error = "InvalidOperationException: EResult=3" };
                using (var card = new CardView(new CardCommandProbe(), 0))
                {
                    card.Update(item, false);
                    var label = CoverRecoveryField<TextBlock>(card, "_status");
                    Require(label.Foreground == PickerStyles.NoticeBrush && !label.Text.Contains("Exception") && !label.Text.Contains("EResult"), "Raw legacy Steam failure reached the card.");
                    Require(CardView.UserNotice(@"invalid | X:\fixture\project.json", "retry") == "retry", "Local path leaked into status text.");
                    item.SafetyBlocked = true;
                    item.Ready = true;
                    item.Error = null;
                    card.Update(item, false);
                    Require(label.Foreground == PickerStyles.ErrorBrush && label.Text.Contains("拦截") && !card.CanPrepare, "Safety failures must override inconsistent ready flags.");
                    Require(!CoverRecoveryField<Button>(card, "_apply").IsEnabled && !CoverRecoveryField<Button>(card, "_preview").IsEnabled, "A blocked candidate has active media commands.");
                    item.SafetyBlocked = false;
                    item.Stage = DownloadStage.Ready;
                    item.Tags = new[] { "Video", "1920 x 1080", "Everyone", "Nature" };
                    item.FromReserve = true;
                    card.Update(item, false);
                    Require(label.Text.Contains("视频") && label.Text.Contains("1920×1080") && label.Text.Contains("自然"), "Card does not describe its artwork.");
                    Require(CoverRecoveryField<TextBlock>(card, "_pool").Text.Contains("备用"), "No indication of reserve origin.");
                }
                return new { typedSafetyBlock = true, details = true };
            });

            Check(results, "card_swap_favorite_and_dislike_are_independent", delegate
            {
                var probe = new CardCommandProbe();
                using (var card = new CardView(probe, 1))
                {
                    var item = new Candidate { Id = "880011", Stage = DownloadStage.Failed };
                    card.Update(item, false);
                    var swap = CoverRecoveryField<Button>(card, "_swap");
                    var star = CoverRecoveryField<Button>(card, "_favorite");
                    var dislike = CoverRecoveryField<Button>(card, "_dislike");
                    Require(swap.IsEnabled && !star.IsEnabled && KeyboardNavigation.GetTabIndex(swap) != KeyboardNavigation.GetTabIndex(dislike), "Unavailable cards need a neutral swap.");
                    swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(probe.Calls.Count == 1 && probe.Calls[0] == "swap 880011", "Neutral swap also changed preferences or applied a wallpaper.");
                    item.Ready = true;
                    item.Stage = DownloadStage.Ready;
                    item.Id = "880012";
                    card.Update(item, false);
                    star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    card.Update(item, false, true);
                    Require(AutomationProperties.GetName(star).Contains("取消收藏"), "Favorite state missing from accessible name.");
                    dislike.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(probe.Calls.Count == 3 && probe.Calls[1] == "star 880012" && probe.Calls[2] == "dislike 880012", "Card commands are coupled or use stale IDs.");
                    card.Update(item, true);
                    Require(!swap.IsEnabled && !star.IsEnabled && !dislike.IsEnabled, "Busy card actions are still enabled.");
                }
                return new { distinctCommands = true, busyGuard = true };
            });
        }
    }
}
