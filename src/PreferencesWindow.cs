// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace DailyWallpaperPicker
{
    internal sealed class PreferencesWindow : PickerDialog
    {
        readonly PickerConfig _settings;
        readonly RecommendationPreferences _filters;
        readonly TextBox _time, _lead, _size, _retain, _reserve, _tags, _keywords;
        readonly CheckBox _visual;

        internal PreferencesWindow(PickerController controller) : base(controller, "推荐设置", 626, 756)
        {
            _settings = controller.GetSettings();
            _filters = controller.GetFilters();
            _time = Entry("提醒时间", _settings.ReminderTime, 5);
            _lead = Entry("提前准备分钟数", Number(_settings.LeadMinutes), 3);
            _size = Entry("单张壁纸上限", Number(_settings.MaxSizeMB), 3);
            _retain = Entry("最近使用的缓存数量", Number(_settings.RetainCount), 2);
            _reserve = Entry("备用壁纸数量", Number(_settings.ReserveCount), 1);
            _tags = Entry("排除的工坊标签", ListText(_filters.ExcludedTags), 0);
            _keywords = Entry("排除的标题关键词", ListText(_filters.ExcludedTitleKeywords), 0);

            var schedule = Section("每日提醒");
            Row(schedule, "提醒时间", "北京时间，24 小时制，例如 23:00", _time);
            Row(schedule, "提前准备", "基础值 10–240 分钟，迟到后自动提前", _lead);
            var storage = Section("下载与缓存");
            Row(storage, "单张大小上限", "1–300 MB，限制新下载的单张壁纸", _size);
            Row(storage, "最近使用", "保留 1–50 张，收藏的壁纸单独保留", _retain);
            Row(storage, "备用壁纸", "额外下载 0–3 张供断网时使用，填 0 关闭", _reserve);

            var preferences = Section("个人偏好");
            _visual = new CheckBox
            {
                Content = "根据封面画面推荐", IsChecked = _settings.VisualRanking,
                Foreground = PickerStyles.TextBrush, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 0, 0), MinHeight = 34
            };
            AutomationProperties.SetName(_visual, "根据封面画面推荐");
            preferences.Children.Add(_visual);
            preferences.Children.Add(Copy("在本机比较封面特征，关闭后仍按标签等条件推荐。", 13, PickerStyles.MutedBrush));
            AddLabel(preferences, "排除的工坊标签");
            preferences.Children.Add(_tags);
            AddLabel(preferences, "排除的标题关键词");
            preferences.Children.Add(_keywords);
            preferences.Children.Add(Copy("每行一项。标签完整匹配，标题包含关键词就排除。", 13, PickerStyles.MutedBrush));

            CloseButton("取消");
            var save = PickerStyles.MakeButton("保存设置", "保存设置", true);
            save.Margin = new Thickness(10, 0, 0, 0);
            save.Click += Save;
            Commands.Children.Add(save);
            SetMessage("仅保存在本机。提醒需要程序运行。", false);
        }

        static void AddLabel(StackPanel panel, string text)
        {
            var label = Copy(text, 14, PickerStyles.TextBrush);
            label.Margin = new Thickness(0, 12, 0, 3);
            panel.Children.Add(label);
        }

        static string Number(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        static string ListText(string[] values) { return String.Join(Environment.NewLine, values ?? new string[0]); }
        internal static string[] SplitList(string text)
        {
            return (text ?? "").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.Trim()).Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static TextBox Entry(string name, string value, int maxLength)
        {
            bool multi = maxLength == 0;
            var input = new TextBox
            {
                Text = value, Background = PickerStyles.CanvasBrush, Foreground = PickerStyles.TextBrush,
                CaretBrush = PickerStyles.TextBrush, BorderBrush = PickerStyles.BorderBrushToken,
                BorderThickness = new Thickness(1), Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 3, 0, 5), FontSize = 14, MaxLength = maxLength,
                Width = multi ? Double.NaN : 92, Height = multi ? 68 : 36,
                TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
                TextAlignment = multi ? TextAlignment.Left : TextAlignment.Center,
                AcceptsReturn = multi
            };
            AutomationProperties.SetName(input, name);
            input.GotKeyboardFocus += delegate
            {
                input.BorderBrush = PickerStyles.AccentBrush;
                if (!multi) input.SelectAll();
            };
            input.LostKeyboardFocus += delegate { input.BorderBrush = PickerStyles.BorderBrushToken; };
            return input;
        }

        StackPanel Section(string title)
        {
            var panel = new StackPanel();
            var heading = Copy(title, 15, PickerStyles.AccentBrush);
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(heading);
            Body.Children.Add(PanelFor(panel));
            return panel;
        }

        static void Row(StackPanel parent, string label, string note, TextBox input)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            var copy = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Copy(label, 14, PickerStyles.TextBrush));
            copy.Children.Add(Copy(note, 12, PickerStyles.MutedBrush));
            row.Children.Add(copy);
            parent.Children.Add(row);
        }

        static int Range(TextBox input, int low, int high)
        {
            int value;
            if (Int32.TryParse(input.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= low && value <= high) return value;
            input.Focus();
            throw new ArgumentException(AutomationProperties.GetName(input) + "应为 " + low + "–" + high + " 的整数。");
        }

        void Save(object sender, RoutedEventArgs args)
        {
            try
            {
                DateTime reminder;
                if (!DateTime.TryParseExact(_time.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.NoCurrentDateDefault, out reminder))
                {
                    _time.Focus();
                    throw new ArgumentException("请输入 00:00 至 23:59 之间的时间。");
                }
                _settings.ReminderTime = reminder.ToString("HH:mm", CultureInfo.InvariantCulture);
                _settings.LeadMinutes = Range(_lead, 10, 240);
                _settings.MaxSizeMB = Range(_size, 1, 300);
                _settings.RetainCount = Range(_retain, 1, 50);
                _settings.ReserveCount = Range(_reserve, 0, 3);
                _settings.VisualRanking = _visual.IsChecked == true;
                _filters.ExcludedTags = SplitList(_tags.Text);
                _filters.ExcludedTitleKeywords = SplitList(_keywords.Text);
                Controller.SaveSettings(_settings, _filters);
                DialogResult = true;
            }
            catch (ArgumentException ex) { SetMessage(ex.Message, true); }
            catch (InvalidOperationException ex) { SetMessage(ex.Message, true); }
            catch (Exception) { SetMessage("未能保存，请检查输入长度和数据目录的写入权限。", true); }
        }
    }
}
