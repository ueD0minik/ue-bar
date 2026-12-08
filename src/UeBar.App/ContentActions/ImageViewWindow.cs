// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static UeBar.App.Settings.SettingsUi;

namespace UeBar.App.ContentActions;

/// <summary>An image of the chat shown big (P3-3): fits the screen, a click or Esc closes it. Memory only.</summary>
internal sealed class ImageViewWindow : Window
{
    public ImageViewWindow(byte[] png)
    {
        UeBar.App.Infrastructure.WindowNames.Apply(this, Localization.Loc.Get("Response_Image"));
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var area = SystemParameters.WorkArea;
        var image = ChatImages.Thumbnail(png, 0);
        var panel = (Color)Application.Current.FindResource("PanelColor");
        panel.A = 0xF4;
        Content = new Border
        {
            Background = new SolidColorBrush(panel),
            BorderBrush = Res("GripBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(10),
            Cursor = Cursors.Hand,
            ToolTip = Localization.Loc.Get("Chat_ImageClose"),
            Child = new Image
            {
                Source = image,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                MaxWidth = area.Width * 0.9,
                MaxHeight = area.Height * 0.9,
            },
        };
        // P3-3-Fix 2: a click or a key closes it, and losing the focus too – but that comes again while it closes
        // ("Visibility cannot be set … while a Window is closing"): closing goes through SafeWindows, later and once.
        UeBar.App.Infrastructure.SafeWindows.Track(this);
        MouseLeftButtonUp += (_, _) => UeBar.App.Infrastructure.SafeWindows.CloseLater(this);
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter or Key.Space)
            {
                UeBar.App.Infrastructure.SafeWindows.CloseLater(this);
            }
        };
        Deactivated += (_, _) => UeBar.App.Infrastructure.SafeWindows.CloseLater(this);
        Closed += (_, _) =>
        {
            Content = null;
            UeBar.App.Infrastructure.MemoryTrim.Soon("the image view"); // the full-size picture is native memory
        };
    }
}
