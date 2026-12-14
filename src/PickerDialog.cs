// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DailyWallpaperPicker
{
    internal abstract class PickerDialog : Window
    {
        protected readonly PickerController Controller;
        protected readonly StackPanel Header = new StackPanel();
        protected readonly StackPanel Body = new StackPanel { Margin = new Thickness(4, 4, 8, 4) };
        protected readonly ScrollViewer Scroll;
        protected readonly TextBlock Message = Copy("", 13, PickerStyles.MutedBrush);
        protected readonly StackPanel Commands = new StackPanel { Orientation = Orientation.Horizontal };

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected PickerDialog(PickerController controller, string title, double width, double height)
        {
            Controller = controller;
            Title = "每日壁纸 · " + title;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Width = Math.Min(width, Math.Max(320, SystemParameters.WorkArea.Width - 36));
            Height = Math.Min(height, Math.Max(280, SystemParameters.WorkArea.Height - 36));
            MinWidth = Math.Min(500, Width);
            MinHeight = Math.Min(408, Height);
            Background = PickerStyles.CanvasBrush;
            Foreground = PickerStyles.TextBrush;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            UseLayoutRounding = true;
            AutomationProperties.SetName(this, title);
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            Resources.Add(typeof(Button), PickerStyles.CreateButtonStyle());
            Resources.Add(typeof(ScrollBar), PickerStyles.CreateScrollBarStyle());
            SourceInitialized += delegate
            {
                int on = 1;
                var handle = new WindowInteropHelper(this).Handle;
                if (DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)) < 0)
                    DwmSetWindowAttribute(handle, 19, ref on, sizeof(int));
            };

            var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16) };
            Header.Margin = new Thickness(4, 0, 4, 12);
            var heading = Copy(title, 24, PickerStyles.TextBrush);
            heading.FontWeight = FontWeights.Bold;
            Header.Children.Add(heading);
            DockPanel.SetDock(Header, Dock.Top);
            root.Children.Add(Header);
            var foot = new DockPanel { Margin = new Thickness(4, 12, 4, 0) };
            DockPanel.SetDock(Commands, Dock.Right);
            foot.Children.Add(Commands);
            Message.Margin = new Thickness(0, 0, 12, 0);
            Message.VerticalAlignment = VerticalAlignment.Center;
            Message.MaxHeight = 70;
            Message.TextTrimming = TextTrimming.CharacterEllipsis;
            foot.Children.Add(Message);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            Scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, Content = Body
            };
            root.Children.Add(Scroll);
            Content = root;
        }

        protected static TextBlock Copy(string value, double size, Brush brush)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap };
        }

        protected static Border PanelFor(UIElement child)
        {
            return new Border
            {
                Background = PickerStyles.CardBrush, BorderBrush = PickerStyles.BorderBrushToken,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 13, 16, 13), Margin = new Thickness(0, 0, 0, 10),
                Child = child
            };
        }

        protected void SetMessage(string text, bool error)
        {
            Message.Foreground = error ? PickerStyles.ErrorBrush : PickerStyles.MutedBrush;
            Message.Text = text;
            Message.ToolTip = text;
        }

        protected Button CloseButton(string label)
        {
            var button = PickerStyles.MakeButton(label, label, false);
            button.IsCancel = true;
            button.MinWidth = 72;
            Commands.Children.Add(button);
            return button;
        }
    }
}
