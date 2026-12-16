// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DailyWallpaperPicker
{
    internal sealed class LibraryWindow : PickerDialog
    {
        const int PageSize = 8;
        readonly WrapPanel _tabs = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        readonly TextBlock _caption = Copy("", 13, PickerStyles.MutedBrush);
        readonly Button _close;
        bool _history, _applying, _preview;
        int _page, _generation;

        internal LibraryWindow(PickerController controller) : base(controller, "收藏与历史", 760, 686)
        {
            Header.Children.Add(_tabs);
            _caption.Margin = new Thickness(0, 8, 0, 0);
            Header.Children.Add(_caption);
            _close = CloseButton("关闭");
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (_applying) args.Cancel = true;
            };
            Closed += delegate
            {
                _generation++;
                if (_preview)
                {
                    try { Controller.HidePreview(); }
                    catch (Exception) { Controller.LogHover("library-preview-close-failed"); }
                }
            };
            _history = controller.State.Favorites.Count == 0;
            Render();
        }

        Button Tab(string label, bool history)
        {
            var button = PickerStyles.MakeButton(label, label + (_history == history ? "，已选中" : ""), _history == history);
            button.Margin = new Thickness(0, 0, 10, 0);
            button.Click += delegate
            {
                _history = history;
                _page = 0;
                Render();
                _tabs.Children[history ? 1 : 0].Focus();
            };
            return button;
        }

        void Render()
        {
            int generation = ++_generation;
            var snapshot = Controller.State;
            var favorites = new HashSet<string>(snapshot.Favorites.Select(x => x.Id));
            var history = snapshot.Choices.Where(x => PickerController.LibraryId(x.Id)).ToList();
            var items = _history ? history.Select(PickerController.HistoryMetadata).ToList()
                : snapshot.Favorites.Where(x => PickerController.LibraryId(x.Id)).ToList();
            _tabs.Children.Clear();
            _tabs.Children.Add(Tab("收藏  " + favorites.Count, false));
            _tabs.Children.Add(Tab("最近使用  " + history.Count, true));
            _caption.Text = _history ? "每张壁纸仅显示最后一次使用的时间。"
                                    : "收藏会保留已有的本机副本。取消收藏后按缓存设置清理。";
            Body.Children.Clear();
            Scroll.ScrollToTop();
            var covers = new List<KeyValuePair<Image, string>>();
            int last = Math.Max(0, (items.Count - 1) / PageSize);
            _page = Math.Max(0, Math.Min(_page, last));
            for (int i = _page * PageSize; i < Math.Min(items.Count, (_page + 1) * PageSize); i++)
            {
                Candidate item = items[i];
                var image = new Image { Width = 108, Height = 64, Stretch = Stretch.UniformToFill };
                covers.Add(new KeyValuePair<Image, string>(image, item.Id));
                Body.Children.Add(Row(item, image, favorites.Contains(item.Id), _history ? LocalDate(history[i].Utc) : ""));
            }
            if (items.Count == 0)
            {
                var copy = Copy(_history ? "还没有使用记录。选中喜欢的壁纸后，可以在这里找回。"
                    : "还没有收藏。点击候选卡片上的收藏按钮，把喜欢的壁纸留在这里。", 15, PickerStyles.TextBrush);
                copy.Margin = new Thickness(12, 28, 12, 28);
                Body.Children.Add(PanelFor(copy));
            }
            if (last > 0)
            {
                var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                nav.Children.Add(PageButton("上一页", -1, _page > 0));
                var index = Copy((_page + 1) + " / " + (last + 1), 13, PickerStyles.MutedBrush);
                index.Margin = new Thickness(14, 0, 14, 0);
                index.VerticalAlignment = VerticalAlignment.Center;
                nav.Children.Add(index);
                nav.Children.Add(PageButton("下一页", 1, _page < last));
                Body.Children.Add(nav);
            }
            SetMessage("仅打开本机缓存，预览和使用前会重新校验。", false);
            LoadCovers(covers, generation);
        }

        static string LocalDate(string text)
        {
            DateTimeOffset time;
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time)
                ? time.ToLocalTime().ToString("yyyy-MM-dd  HH:mm") : "";
        }

        Button PageButton(string label, int step, bool enabled)
        {
            var button = PickerStyles.MakeButton(label, label, false);
            button.IsEnabled = enabled;
            button.Click += delegate { _page += step; Render(); };
            return button;
        }

        Border Row(Candidate item, Image image, bool favorite, string when)
        {
            bool cached = Controller.HasLibraryCache(item.Id);
            string title = String.IsNullOrWhiteSpace(item.Title) ? "工坊作品 " + item.Id : item.Title;
            var outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition());
            var placeholder = new Grid { Background = PickerStyles.CanvasBrush, VerticalAlignment = VerticalAlignment.Center };
            var placeholderText = Copy("暂无封面", 12, PickerStyles.MutedBrush);
            placeholderText.HorizontalAlignment = HorizontalAlignment.Center;
            placeholderText.VerticalAlignment = VerticalAlignment.Center;
            placeholder.Children.Add(placeholderText);
            placeholder.Children.Add(image);
            AutomationProperties.SetName(image, title + "，壁纸封面");
            outer.Children.Add(placeholder);
            var detail = new DockPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(detail, 1);
            outer.Children.Add(detail);
            var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var pin = PickerStyles.MakeButton(favorite ? "取消收藏" : "收藏", (favorite ? "取消收藏 " : "收藏 ") + title, false);
            pin.Click += delegate
            {
                try
                {
                    Controller.ToggleFavorite(item.Id);
                    double offset = Scroll.VerticalOffset;
                    Render();
                    Scroll.ScrollToVerticalOffset(offset);
                    SetMessage(favorite ? "已取消收藏。" : "已加入收藏。", false);
                }
                catch (Exception) { SetMessage("收藏未保存，请稍后重试。", true); }
            };
            var preview = PickerStyles.MakeButton("预览", "预览 " + title, false);
            var apply = PickerStyles.MakeButton("使用这张", "使用这张壁纸 " + title, true);
            preview.IsEnabled = apply.IsEnabled = cached;
            preview.Click += delegate { Open(item.Id, false); };
            apply.Click += delegate { Open(item.Id, true); };
            foreach (var button in new[] { pin, preview, apply })
            {
                button.Margin = new Thickness(0, 4, 8, 4);
                actions.Children.Add(button);
            }
            DockPanel.SetDock(actions, Dock.Right);
            detail.Children.Add(actions);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var name = Copy(title, 15, PickerStyles.TextBrush);
            name.FontWeight = FontWeights.SemiBold;
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = title;
            name.Margin = new Thickness(0, 0, 0, 4);
            text.Children.Add(name);
            text.Children.Add(Copy((when.Length == 0 ? "" : when + "   ·   ") + (cached ? "本机有缓存" : "仅有记录"),
                12, PickerStyles.MutedBrush));
            detail.Children.Add(text);
            outer.SizeChanged += delegate
            {
                DockPanel.SetDock(actions, outer.ActualWidth < 580 ? Dock.Bottom : Dock.Right);
                placeholder.Visibility = outer.ActualWidth < 422 ? Visibility.Collapsed : Visibility.Visible;
            };
            return PanelFor(outer);
        }

        async void Open(string id, bool apply)
        {
            _applying = apply;
            _close.IsEnabled = !apply;
            Body.IsEnabled = _tabs.IsEnabled = false;
            SetMessage("正在校验本机副本…", false);
            try
            {
                if (apply)
                {
                    await Controller.ApplyLibraryAsync(id);
                    _preview = false;
                    SetMessage("已换上所选壁纸。", false);
                }
                else
                {
                    _preview = true;
                    await Controller.PreviewLibraryAsync(id);
                    SetMessage("独立预览窗口已打开，关闭此窗口时将结束预览。", false);
                }
            }
            catch (WallpaperCompatibilityException ex) { SetMessage(ex.Message, true); }
            catch (WallpaperSafetyException) { SetMessage("安全检查未通过，已停止打开该壁纸。", true); }
            catch (OperationCanceledException) { SetMessage("操作已取消。", false); }
            catch (Exception) { SetMessage("未能完成操作，请检查本机缓存和 Wallpaper Engine。", true); }
            finally
            {
                _applying = false;
                Body.IsEnabled = _tabs.IsEnabled = _close.IsEnabled = true;
            }
        }

        async void LoadCovers(List<KeyValuePair<Image, string>> covers, int generation)
        {
            // Decode one cover at a time. Never use a path supplied by history.
            foreach (var pair in covers)
            {
                if (generation != _generation) return;
                try
                {
                    string path = Path.Combine(Controller.DataDirectory, "thumbnails", pair.Value + ".img");
                    var source = await Task.Run(() =>
                    {
                        CacheStore.NoLinkedAncestors(path);
                        if (!File.Exists(path)) return null;
                        var poster = CoverAnimation.Load(path).Poster;
                        double scale = Math.Min(1, 240.0 / Math.Max(poster.PixelWidth, poster.PixelHeight));
                        var scaled = new TransformedBitmap(poster, new ScaleTransform(scale, scale));
                        var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
                        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
                        var copy = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96,
                            PixelFormats.Bgra32, null, pixels, bgra.PixelWidth * 4);
                        copy.Freeze();
                        return copy;
                    });
                    if (generation == _generation && source != null)
                    {
                        ((Grid)pair.Key.Parent).Children[0].Visibility = Visibility.Collapsed;
                        pair.Key.Source = source;
                    }
                }
                catch (Exception) { /* Optional artwork never blocks library commands. */ }
            }
        }
    }
}
