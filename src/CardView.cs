// Copyright (C) 2026 wzt20061102-wq
// Licensed under GNU GPL v3 only, with the additional Steamworks linking
// permission in LICENSE.STEAMWORKS-EXCEPTION. See LICENSE for full terms.

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DailyWallpaperPicker
{
    /// <summary>Card commands are explicit; rendering a candidate cannot apply a wallpaper.</summary>
    internal interface ICardActions
    {
        bool ActionsUnavailable { get; }
        bool IsDisposed { get; }
        void BeginHover(CardView card);
        void EndHover(CardView card, string reason);
        void InvalidatePrepared(string reason);
        Task DislikeAsync(string itemId);
        Task ApplyAsync(string itemId);
        Task PreviewAsync(string itemId);
        void RefreshCards();
        bool CanRestoreFocus(IInputElement focused, IInputElement original);
    }
    internal interface ICardSelection
    {
        Task SwapAsync(string itemId);
        void ToggleFavorite(string itemId);
    }
    /// <summary>A single candidate card, with explicit commands and typed status rendering.</summary>
    internal sealed class CardView : IDisposable
    {
        private readonly ICardActions _owner;
        private readonly int _index;
        private readonly Image _image;
        private readonly AnimatedCoverPlayer _coverPlayer;
        private readonly Grid _previewPanel;
        private readonly Grid _imagePlaceholder;
        private readonly TextBlock _placeholderText;
        private readonly TextBlock _pool;
        private readonly TextBlock _title;
        private readonly TextBlock _status;
        private readonly Border _statusPanel;
        private readonly ProgressBar _progress;
        private readonly Button _preview;
        private readonly Button _apply;
        private readonly Button _dislike;
        private readonly Button _swap;
        private readonly Button _favorite;
        private bool _dislikeRunning;
        private bool _swapRunning;
        private string _itemId;
        private string _loadedImagePath;
        private string _failedImagePath;
        private DateTime _retryImageAfterUtc;
        private int _coverGeneration;
        private bool _disposed;
        private string _projectPath;
        private bool _hoverReady;
        private bool _knownSceneOnly;
        private bool _knownVideoOnly;
        private bool _sideBySide;
        public Border Root { get; private set; }
        public string ItemId { get { return _itemId; } }
        public string ProjectPath { get { return _projectPath; } }
        public bool IsKnownSceneOnly { get { return _knownSceneOnly; } }
        public bool IsKnownVideoOnly { get { return _knownVideoOnly; } }
        public bool CanPrepare { get { return _hoverReady && !String.IsNullOrEmpty(_itemId); } }
        public bool CanHover { get { return CanPrepare && _previewPanel.IsMouseOver; } }
        public bool HasAnimatedCover { get { return _coverPlayer.CanPlay; } }
        public bool CoverPlaying { get { return _coverPlayer.IsPlaying; } }
        public void PlayCover() { _coverPlayer.Play(); }
        public void StopCover() { _coverPlayer.Stop(); }

        public CardView(ICardActions owner, int index)
        {
            _owner = owner;
            _index = index;
            Root = new Border
            {
                Background = PickerStyles.CardBrush,
                BorderBrush = PickerStyles.BorderBrushToken,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(12),
                VerticalAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(Root, "候选壁纸 " + (index + 1).ToString(CultureInfo.InvariantCulture));
            var layout = new DockPanel();
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Root.Child = layout;
            var previewPanel = new Grid { Height = 184, Background = PickerStyles.Brush("#1B1D23"), ClipToBounds = true };
            _previewPanel = previewPanel;
            previewPanel.MouseEnter += delegate { _owner.BeginHover(this); };
            previewPanel.MouseLeave += delegate { _owner.EndHover(this, "pointer-left"); };
            previewPanel.SizeChanged += delegate
            {
                double desiredHeight = _sideBySide ? 132 : Math.Max(120, Math.Min(270, previewPanel.ActualWidth * 0.68));
                if (Math.Abs(previewPanel.Height - desiredHeight) > 0.5) previewPanel.Height = desiredHeight;
                previewPanel.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, previewPanel.ActualWidth), Math.Max(0, previewPanel.ActualHeight)), 12, 12);
            };
            _image = new Image { Stretch = Stretch.UniformToFill, SnapsToDevicePixels = true };
            _coverPlayer = new AnimatedCoverPlayer(_image, SetHoverState);
            AutomationProperties.SetAutomationId(_image, "Candidate" + (index + 1).ToString(CultureInfo.InvariantCulture) + "Cover");
            SetHoverState("static");
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            _imagePlaceholder = new Grid();
            var placeholderStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            placeholderStack.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 3,27 L 16,12 L 25,22 L 33,14 L 45,27 M 30,5 A 3,3 0 1 1 30,11 A 3,3 0 1 1 30,5"),
                Stroke = PickerStyles.Brush("#515563"), StrokeThickness = 1.2, Width = 48, Height = 32,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            _placeholderText = new TextBlock
            {
                Text = "等待候选", Foreground = PickerStyles.MutedBrush, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 0)
            };
            placeholderStack.Children.Add(_placeholderText);
            _imagePlaceholder.Children.Add(placeholderStack);
            previewPanel.Children.Add(_image);
            previewPanel.Children.Add(_imagePlaceholder);
            _pool = new TextBlock { Foreground = PickerStyles.TextBrush, FontSize = 12, FontWeight = FontWeights.Medium };
            var poolBadge = new Border
            {
                Background = PickerStyles.Brush("#D0171820"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10), Child = _pool, IsHitTestVisible = false
            };
            previewPanel.Children.Add(poolBadge);
            _status = new TextBlock
            {
                Foreground = PickerStyles.TextBrush, FontSize = 12, MaxHeight = 36, LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis
            };
            AutomationProperties.SetName(_status, "候选 " + (index + 1).ToString(CultureInfo.InvariantCulture) + " 下载状态");
            _progress = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Height = 3, Margin = new Thickness(0, 6, 0, 0),
                Background = PickerStyles.Brush("#554B5061"), Foreground = PickerStyles.AccentBrush, BorderThickness = new Thickness(0)
            };
            var statusContent = new StackPanel();
            statusContent.Children.Add(_status);
            statusContent.Children.Add(_progress);
            _statusPanel = new Border
            {
                Margin = new Thickness(3, 1, 3, 6), Height = 38, Child = statusContent
            };
            DockPanel.SetDock(previewPanel, Dock.Top);
            layout.Children.Add(previewPanel);
            layout.Children.Add(content);
            var titleRow = new Grid { Margin = new Thickness(3, 9, 0, 0) };
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _title = new TextBlock
            {
                FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleRow.Children.Add(_title);
            content.Children.Add(titleRow);
            content.Children.Add(_statusPanel);
            var actions = new Grid();
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            var selection = owner as ICardSelection;
            int firstTab = 2 + index * 5;
            string prefix = "Candidate" + (index + 1).ToString(CultureInfo.InvariantCulture);
            _favorite = PickerStyles.IconButton("收藏", "M12 21 L3.6 12.6 C-2 7.4 4.5 -1.3 10.4 4.1 L12 5.7 13.6 4.1 C19.5 -1.3 26 7.4 20.4 12.6 Z");
            AutomationProperties.SetAutomationId(_favorite, prefix + "Favorite");
            KeyboardNavigation.SetTabIndex(_favorite, firstTab);
            _favorite.Click += delegate
            {
                if (_favorite.IsEnabled && selection != null && !String.IsNullOrEmpty(_itemId) && !_owner.ActionsUnavailable)
                    selection.ToggleFavorite(_itemId);
            };
            Grid.SetColumn(_favorite, 1);
            titleRow.Children.Add(_favorite);
            _dislike = PickerStyles.IconButton("不喜欢", "M19 4 H22 V14 H19 Z M16 4 H6 Q4.5 4 4 6 L2 12 Q1.5 14 4 14 H9 L8 19 Q8 22 11 21 L16 14 Z");
            Grid.SetColumn(_dislike, 2);
            titleRow.Children.Add(_dislike);
            AutomationProperties.SetAutomationId(_dislike, "Candidate" + (index + 1).ToString(CultureInfo.InvariantCulture) + "Dislike");
            AutomationProperties.SetHelpText(_dislike, "只更换这张候选，以后减少相似推荐；桌面保持不变。");
            KeyboardNavigation.SetTabIndex(_dislike, firstTab + 1);
            _dislike.ToolTip = "不喜欢，换一张并减少相似推荐";
            _dislike.Click += async delegate
            {
                string id = _itemId;
                if (String.IsNullOrEmpty(id) || _dislikeRunning || _owner.ActionsUnavailable) return;
                bool restoreFocus = _dislike.IsKeyboardFocusWithin;
                _dislikeRunning = true;
                _owner.EndHover(this, "dislike");
                try { await _owner.DislikeAsync(id); }
                finally
                {
                    _dislikeRunning = false;
                    if (!_owner.IsDisposed)
                    {
                        _owner.RefreshCards();
                        IInputElement focused = Keyboard.FocusedElement;
                        if (restoreFocus && _owner.CanRestoreFocus(focused, _dislike))
                        {
                            if (!String.Equals(id, _itemId, StringComparison.Ordinal) && _preview.IsEnabled) _preview.Focus();
                            else if (_dislike.IsEnabled) _dislike.Focus();
                        }
                    }
                }
            };
            _swap = PickerStyles.MakeButton("换一张", "换一张，不影响偏好", false);
            AutomationProperties.SetAutomationId(_swap, prefix + "Swap");
            KeyboardNavigation.SetTabIndex(_swap, firstTab + 2);
            _swap.Padding = new Thickness(2, 7, 2, 7);
            _swap.Background = Brushes.Transparent;
            _swap.ToolTip = "只换这张，不影响偏好";
            _swap.Click += async delegate
            {
                string id = _itemId;
                if (selection == null || String.IsNullOrEmpty(id) || _swapRunning || _owner.ActionsUnavailable) return;
                bool restore = _swap.IsKeyboardFocusWithin;
                _swapRunning = true;
                _owner.EndHover(this, "swap");
                try { await selection.SwapAsync(id); }
                finally
                {
                    _swapRunning = false;
                    if (!_owner.IsDisposed)
                    {
                        _owner.RefreshCards();
                        if (restore && _owner.CanRestoreFocus(Keyboard.FocusedElement, _swap) && _swap.IsEnabled) _swap.Focus();
                    }
                }
            };
            _apply = PickerStyles.MakeButton("使用这张", "使用候选 " + (index + 1).ToString(CultureInfo.InvariantCulture), true);
            AutomationProperties.SetAutomationId(_apply, "Candidate" + (index + 1).ToString(CultureInfo.InvariantCulture) + "Use");
            KeyboardNavigation.SetTabIndex(_apply, firstTab + 4);
            _apply.Padding = new Thickness(2, 7, 2, 7);
            _apply.Click += async delegate
            {
                string id = _itemId;
                if (!_apply.IsEnabled || String.IsNullOrEmpty(id)) return;
                await _owner.ApplyAsync(id);
            };
            _preview = PickerStyles.MakeButton("预览", "预览候选 " + (index + 1).ToString(CultureInfo.InvariantCulture), false);
            AutomationProperties.SetAutomationId(_preview, "Candidate" + (index + 1).ToString(CultureInfo.InvariantCulture) + "Preview");
            KeyboardNavigation.SetTabIndex(_preview, firstTab + 3);
            _preview.Padding = new Thickness(6, 7, 6, 7);
            _preview.Click += async delegate
            {
                string id = _itemId;
                if (!_preview.IsEnabled || String.IsNullOrEmpty(id)) return;
                await _owner.PreviewAsync(id);
            };
            Grid.SetColumn(_preview, 2);
            Grid.SetColumn(_apply, 4);
            actions.Children.Add(_swap);
            actions.Children.Add(_preview);
            actions.Children.Add(_apply);
            content.Children.Add(actions);
        }

        // With stacked cards the poster belongs beside the controls. A full-width
        // poster alone would otherwise fill the entire viewport on small displays.
        internal void FitStackedLayout(bool stacked, double width)
        {
            _sideBySide = stacked && width >= 400;
            DockPanel.SetDock(_previewPanel, _sideBySide ? Dock.Left : Dock.Top);
            _previewPanel.Width = _sideBySide ? Math.Min(250, Math.Floor(width * 0.36)) : Double.NaN;
            _previewPanel.Margin = _sideBySide ? new Thickness(0, 0, 12, 0) : new Thickness(0);
            _previewPanel.Height = _sideBySide ? 132 : Math.Max(120, Math.Min(270, _previewPanel.ActualWidth * 0.68));
        }

        public void Update(Candidate item, bool busy, bool favorite = false)
        {
            string nextId = item == null ? null : item.Id;
            string nextProject = item == null ? null : item.ProjectPath;
            bool nextReady = IsReady(item) && !busy;
            bool identityChanged = !String.Equals(_itemId, nextId, StringComparison.Ordinal)
                || !String.Equals(_projectPath, nextProject, StringComparison.OrdinalIgnoreCase);
            if (identityChanged || (_hoverReady && !nextReady)) _owner.InvalidatePrepared(identityChanged ? "candidate-changed" : "candidate-unavailable");
            if (identityChanged) { SetHoverState("static"); SetHoverTip(null); }
            _hoverReady = nextReady;
            _projectPath = nextProject;
            string[] tags = item == null || item.Tags == null ? new string[0] : item.Tags;
            bool scene = Array.Exists(tags, delegate(string tag) { return String.Equals(tag, "Scene", StringComparison.OrdinalIgnoreCase); });
            bool video = Array.Exists(tags, delegate(string tag) { return String.Equals(tag, "Video", StringComparison.OrdinalIgnoreCase); });
            _knownSceneOnly = scene && !video;
            _knownVideoOnly = video && !scene;
            _itemId = item == null ? null : item.Id;
            _pool.Text = item != null && item.FromReserve ? "备用精选" : PoolName(item == null ? null : item.Pool, _index);
            _title.Text = item == null ? "正在寻找新壁纸" : (String.IsNullOrWhiteSpace(item.Title) ? "未命名壁纸" : item.Title);
            _title.ToolTip = _title.Text;
            _apply.IsEnabled = _preview.IsEnabled = nextReady;
            _swap.IsEnabled = !busy && !String.IsNullOrEmpty(_itemId) && !_swapRunning;
            _swap.Content = _swapRunning ? "更换中" : "换一张";
            _favorite.IsEnabled = nextReady;
            var heart = (System.Windows.Shapes.Path)_favorite.Content;
            heart.Stroke = favorite ? PickerStyles.AccentBrush : PickerStyles.MutedBrush;
            heart.Fill = favorite ? PickerStyles.AccentBrush : Brushes.Transparent;
            _favorite.ToolTip = favorite ? "取消收藏" : "加入收藏";
            AutomationProperties.SetName(_favorite, _favorite.ToolTip + "：" + _title.Text);
            AutomationProperties.SetName(_swap, "换一张，不影响偏好：" + _title.Text);
            _dislike.IsEnabled = item != null && !String.IsNullOrEmpty(item.Id) && !busy && !_dislikeRunning;
            AutomationProperties.SetItemStatus(_dislike, _dislikeRunning ? "正在换一张" : "");
            if (item != null)
            {
                AutomationProperties.SetName(_apply, "使用这张：" + _title.Text);
                AutomationProperties.SetName(_preview, "预览：" + _title.Text);
                AutomationProperties.SetName(_dislike, "不喜欢：" + _title.Text + "，换一张");
            }
            bool failed = item != null && (item.Stage == DownloadStage.Failed || !String.IsNullOrEmpty(item.Error));
            string status = item == null ? "连接 Steam 后准备候选" : StatusText(item);
            _status.Text = status;
            _status.ToolTip = status;
            _status.Foreground = item != null && item.SafetyBlocked ? PickerStyles.ErrorBrush
                : IsReady(item) ? PickerStyles.MutedBrush : PickerStyles.NoticeBrush;
            _statusPanel.ToolTip = status;
            _progress.IsIndeterminate = item != null && !item.Ready && !failed && item.Total <= 0 && item.Stage == DownloadStage.Downloading;
            _progress.Value = item != null && item.Total > 0 ? Math.Min(100, Math.Max(0, (double)item.Downloaded / item.Total * 100)) : 0;
            _progress.Visibility = item != null && !item.Ready && !failed && item.Stage == DownloadStage.Downloading ? Visibility.Visible : Visibility.Collapsed;
            LoadImage(item == null ? null : item.ThumbnailPath);
            AutomationProperties.SetName(_image, item == null ? "候选封面待加载" : _title.Text + "，创意工坊封面");
        }

        public void AttachPlayer(MediaElement player)
        {
            // Keep the pool badge above the video, and the static cover below it.
            _previewPanel.Children.Insert(2, player);
        }

        public void DetachPlayer(MediaElement player)
        {
            if (player != null) _previewPanel.Children.Remove(player);
        }

        public void SetHoverState(string state)
        {
            AutomationProperties.SetItemStatus(_image, state);
            AutomationProperties.SetHelpText(_image, "悬停预览：" + state);
        }

        public void SetHoverTip(string text)
        {
            _previewPanel.ToolTip = null;
            AutomationProperties.SetHelpText(_previewPanel, text ?? String.Empty);
        }

        private async void LoadImage(string path)
        {
            string key = (_itemId ?? "") + "|" + (path ?? "");
            try
            {
                if (!String.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    var info = new FileInfo(path);
                    key = (_itemId ?? "") + "|" + Path.GetFullPath(path) + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (String.Equals(key, _loadedImagePath, StringComparison.OrdinalIgnoreCase)) return;
            if (String.Equals(key, _failedImagePath, StringComparison.OrdinalIgnoreCase)
                && DateTime.UtcNow < _retryImageAfterUtc) return;
            _loadedImagePath = key;
            int generation = ++_coverGeneration;
            _owner.EndHover(this, "cover-reloading");
            _coverPlayer.SetAnimation(null);
            _imagePlaceholder.Visibility = Visibility.Visible;
            _placeholderText.Text = String.IsNullOrEmpty(_itemId) ? "等待候选" : "封面加载中";
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try
            {
                var cover = await Task.Run(() => CoverAnimation.Load(path));
                if (_disposed || _owner.IsDisposed || generation != _coverGeneration) return;
                _coverPlayer.SetAnimation(cover);
                _failedImagePath = null;
                _imagePlaceholder.Visibility = Visibility.Collapsed;
                if (CanHover) _owner.BeginHover(this);
            }
            catch (Exception)
            {
                if (_disposed || _owner.IsDisposed || generation != _coverGeneration) return;
                // Keep duplicate renders from starting parallel decoders, but do not
                // remember a failed attempt as a successful load for this identity.
                _loadedImagePath = null;
                _failedImagePath = key;
                _retryImageAfterUtc = DateTime.UtcNow.AddSeconds(2);
                _placeholderText.Text = "封面暂不可用";
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _coverGeneration++;
            _coverPlayer.Dispose();
        }

        private static string PoolName(string value, int index)
        {
            if (String.Equals(value, "popular", StringComparison.OrdinalIgnoreCase)) return "猜你喜欢";
            if (String.Equals(value, "newest", StringComparison.OrdinalIgnoreCase)) return "探索新风格";
            if (String.Equals(value, "classic", StringComparison.OrdinalIgnoreCase)) return "意外惊喜";
            return new[] { "猜你喜欢", "探索新风格", "意外惊喜" }[index];
        }

        internal static bool IsReady(Candidate item)
        {
            return item != null && item.Ready && !item.SafetyBlocked && item.Stage != DownloadStage.Failed
                && item.Stage != DownloadStage.Incompatible && String.IsNullOrEmpty(item.Error);
        }

        private static string TopicLabel(string tag)
        {
            switch ((tag ?? "").Trim().ToLowerInvariant())
            {
                case "nature": return "自然";
                case "anime": return "动漫";
                case "sci-fi": case "science fiction": return "科幻";
                case "games": case "game": return "游戏";
                case "girls": case "guys": return "人物";
                case "technology": return "科技";
                case "abstract": return "抽象";
                case "fantasy": return "奇幻";
                case "cyberpunk": return "赛博朋克";
                case "landscape": return "风景";
                case "animals": return "动物";
                case "vehicles": return "载具";
                case "space": return "太空";
                case "sports": return "运动";
                case "pixel art": return "像素";
                case "cartoon": return "卡通";
                case "retro": return "复古";
                case "music": return "音乐";
                case "movies": return "电影";
                case "television": return "影视";
                default: return null;
            }
        }

        private static string Metadata(Candidate item)
        {
            string[] tags = item.Tags ?? new string[0];
            string type = tags.Contains("Video", StringComparer.OrdinalIgnoreCase) ? "动态视频" :
                tags.Contains("Scene", StringComparer.OrdinalIgnoreCase) ? "动态场景" : "已就绪";
            string topic = tags.Select(TopicLabel).FirstOrDefault(value => value != null);
            string resolution = null;
            foreach (string tag in tags)
            {
                var match = Regex.Match(tag ?? "", @"^(\d{2,5})\s*[xX×]\s*(\d{2,5})$");
                if (match.Success) { resolution = match.Groups[1].Value + "×" + match.Groups[2].Value; break; }
                if (String.Equals(tag, "Dynamic resolution", StringComparison.OrdinalIgnoreCase)) resolution = "自适应";
            }
            return String.Join("  ·  ", new[] { type, resolution, topic }.Where(x => x != null));
        }

        internal static string StatusText(Candidate item)
        {
            if (item.SafetyBlocked) return "安全检查未通过，已拦截。可换一张。";
            if (item.Stage == DownloadStage.Incompatible)
                return "版本不兼容，请更新 Wallpaper Engine 后重试，或换一张。";
            if (!String.IsNullOrWhiteSpace(item.Error))
            {
                // Older saved failures may include raw exception types and local paths.
                return UserNotice(item.Error, "暂未下载完成，稍后自动重试。");
            }
            if (IsReady(item)) return Metadata(item);
            switch (item.Stage)
            {
                case DownloadStage.Downloading:
                    return item.Total > 0
                        ? "下载中 " + Megabytes(item.Downloaded) + " / " + Megabytes(item.Total) + " MB"
                        : "正在等待 Steam 下载…";
                case DownloadStage.Verifying: return "正在核验文件并检查安全性…";
                case DownloadStage.Failed: return "尚未准备好，可稍后重试";
                default: return "等待下载";
            }
        }
        internal static string UserNotice(string message, string fallback)
        {
            if (String.IsNullOrWhiteSpace(message)) return message;
            return message.Contains("Exception") || message.Contains(@":\") || message.Contains(@"\\")
                || message.Contains("EResult") || message.Contains("://") ? fallback : message;
        }
        private static string Megabytes(long value)
        {
            return Math.Max(0, value / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
