using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>使用指南各页的操作说明、常用路径和工具目录。</summary>
public sealed partial class HelpWindow
{
    void BuildSteps()
    {
        _steps = new()
        {
            ("\uE945", Loc.T(K.Help.QuickStart), p =>
            {
                KV(p, KeysFor(GestureActions.Select, GestureActions.SelectOnly), Loc.T(K.Help.SetTheCaptureRegionDrag), keys: true);
                KV(p, KeysFor(GestureActions.GrabStill, GestureActions.GrabWindow, GestureActions.CaptureFrame), Loc.T(K.Help.CaptureTheShotLands), keys: true);
                KV(p, KeysFor(GestureActions.RecordStart, GestureActions.RecordToggle), Loc.T(K.Help.RecordStartStop), keys: true);
                KV(p, KeysFor(GestureActions.OpenHistory), Loc.T(K.Help.HistoryUse), keys: true);
                KV(p, Loc.T(K.Help.EditorOutputActions), Loc.T(K.Help.InTheEditorDoneCopies));
                KV(p, EditorKeysFor("close"), Loc.T(K.Help.CloseEditor), keys: true);
                KV(p, EditorKeysFor("help"), Loc.T(K.Help.ThisGuideIsAlwaysOne), keys: true);
                Note(p, Loc.T(K.Help.EveryKeyIsADefault));
            }),

            ("\uE7A8", Loc.T(K.Help.ChooseTheRegion), p =>
            {
                KV(p, Loc.T(K.Help.DragABox), Loc.T(K.Help.AnyRectangleTheWheelResizes));
                KV(p, Loc.T(K.Help.Hover), Loc.T(K.Help.SnapsToTheWholeWindow));
                var settings = SettingsService.Shared?.Current;
                string Chord(string? key) => string.IsNullOrWhiteSpace(key) ? Loc.T(K.Common.NoKey) : key;
                KV(p, Chord(settings?.PickerConfirmChord) + " / " + Chord(settings?.PickerCancelChord),
                    Loc.T(K.Help.ConfirmRegionCancel), keys: true);
                KV(p, Loc.T(K.Help.ClearTheRegion), Loc.T(K.Help.InTheTrayMenuGoes));
                Note(p, Loc.T(K.Help.SettingsCanKeepTheRegion));
            }),

            ("\uE7B5", Loc.T(K.Common.Capture), p =>
            {
                KV(p, Loc.T(K.Help.TriggerCaptures), Loc.T(K.Help.WithARegionItCaptures));
                KV(p, Loc.T(K.Help.AfterCapture), Loc.T(K.Help.SetPerHotkeyFloatingCard));
                KV(p, Loc.T(K.Help.FloatingCard), Loc.T(K.Help.ClickItToOpen));
                KV(p, Loc.T(K.Help.Sound), Loc.T(K.Help.OffFlickYourOwnOgg));
                Note(p, Loc.T(K.Help.AfterCaptureIsSetPer));
            }),

            ("\uE713", Loc.T(K.Behaviors.Title), p =>
            {
                KV(p, Loc.T(K.Settings.Hotkeys), Loc.T(K.Help.BehaviorBasics));
                KV(p, Loc.T(K.Behaviors.ShotCopy), Loc.T(K.Help.CustomFlow));
                KV(p, Loc.T(K.Hotkeys.ChainTitle), Loc.T(K.Help.FlowOrder));
                KV(p, Loc.T(K.Behaviors.Events), Loc.T(K.Help.EditSteps));
                Note(p, Loc.T(K.Help.RecoverFlow));
                var link = Fluent.RoundButton(Loc.T(K.Help.GoBehavior), Theme.RowBg, Theme.Text, 14, true);
                link.Margin = new Thickness(0, 10, 0, 0);
                link.HorizontalAlignment = HorizontalAlignment.Left;
                link.Tag = "guide-behaviors";
                link.Click += (_, _) => SettingsWindow.ShowOrFocus("behaviors");
                p.Children.Add(link);
            }),

            ("\uE714", Loc.T(K.Common.Recording), p =>
            {
                KV(p, KeysFor(GestureActions.RecordToggle, GestureActions.RecordStart, GestureActions.RecordStop), Loc.T(K.Help.RecordStartStop), keys: true);
                KV(p, Loc.T(K.Help.FrameRate), Loc.T(K.Help.ManualFollowMonitorRefreshRecords));
                KV(p, Loc.T(K.Help.Format), Loc.T(K.Help.GifPlaysEverywhereMp4Webm));
                KV(p, Loc.T(K.Help.AfterRecording), Loc.T(K.Help.OpensInTheEditor));
                Note(p, Loc.T(K.Help.TheRecordingBorder));
            }),

            ("\uE70F", Loc.T(K.Common.Editor), p =>
            {
                KV(p, EditorKeysFor("play-toggle", "frame-prev", "frame-next"), Loc.T(K.Help.PlayAndPauseStep), keys: true);
                KV(p, Loc.T(K.Help.EditorWheel), Loc.T(K.Help.ZoomToInspectPixels));
                KV(p, Loc.T(K.Help.RecordingTimeline), Loc.T(K.Editor.TimelineHint));
                KV(p, EditorKeysFor("trim-a", "trim-b"), Loc.T(K.Help.TrimTheHead), keys: true);
                KV(p, Loc.T(K.Help.EditorOutputActions), Loc.T(K.Help.DoneCopiesTheClipCancel));
                KV(p, EditorKeysFor("close"), Loc.T(K.Help.CloseEditor), keys: true);
                KV(p, EditorKeysFor("save-frame", "save-recording"), Loc.T(K.Help.SaveTheCurrentFrameAs), keys: true);
                Note(p, Loc.T(K.Help.FilmStripHint));
            }),

            ("\uE71C", Loc.T(K.Help.EditorDrawing), Tools),

            ("\uE718", Loc.T(K.Common.Pin), p =>
            {
                KV(p, EditorKeysFor("pin-frame"), Loc.T(K.Help.PinsTheCurrentFrameFrom), keys: true);
                KV(p, Loc.T(K.Help.Wheel), Loc.T(K.Help.ZoomThePinChangeOpacity));
                KV(p, Loc.T(K.Help.Drag), Loc.T(K.Help.PinSnappingLinesThePin));
                KV(p, Loc.T(K.Help.ArrowKeys), Loc.T(K.Help.NudgeThePinOnePixel));
                KV(p, Loc.T(K.Help.EscRightClick), Loc.T(K.Help.CloseTheMenuSavesReads));
                Note(p, Loc.T(K.Help.TheSnappingSwitchLives));
            }),

            ("\uE8C1", Loc.T(K.Common.RecognizeText), p =>
            {
                KV(p, EditorKeysFor("ocr"), Loc.T(K.Help.RecognizeTheCurrentFrameResults), keys: true);
                KV(p, Loc.T(K.Help.RightClickAPin), Loc.T(K.Help.PinsCanBeRead));
                Note(p, Loc.T(K.Help.UsesTheBuiltInWindows));
            }),

            ("\uE713", Loc.T(K.Help.MoreToTry), p =>
            {
                KV(p, Loc.T(K.Common.DelayedCapture), Loc.T(K.Help.CountsDownBeforeShootingSo));
                KV(p, Loc.T(K.Common.ScrollingCapture), Loc.T(K.Help.StitchesALongPage));
                KV(p, Loc.T(K.Help.DoubleClickTheCanvas), Loc.T(K.Help.JumpsBetweenActualAnd));
                KV(p, Loc.T(K.Help.KeySettings), Loc.T(K.Help.GlobalHotkeysAndTheEditor));
                KV(p, Loc.T(K.Help.TrayMenu), Loc.T(K.Help.PauseGesturesClearRegionSettings));
                KV(p, Loc.T(K.Common.Appearance), Loc.T(K.Help.TheThemeFollowsTheSystem));
                Note(p, Loc.T(K.Help.ThisPageIsOnly));
            }),
        };
    }

    /// <summary>「工具」这一页：绘图工具排成两张一行的卡片，图标 + 名字 + 键位。
    /// 每个工具那句长说明进 tooltip：一列长句把这一页撑成一屏滚动，扫一眼反而抓不到重点。</summary>
    /// <param name="p">这一页的正文面板。</param>
    void Tools(StackPanel p)
    {
        var grid = new UniformGrid { Columns = 2 };
        foreach (var t in ToolCatalog.Tools) grid.Children.Add(ToolCard(t));
        p.Children.Add(grid);
        p.Children.Add(new TextBlock
        {
            Text = Loc.F(K.Help.PressTheToolKeyAgain, EditorKeysFor("tool.X")),
            FontSize = 11.5,
            Foreground = Theme.TextDimBrush,
            Margin = new Thickness(2, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
    }

    /// <summary>一张工具卡：图标、名字、绑到的键。悬停填色，长说明在 tooltip。</summary>
    /// <param name="t">目录里的一条工具。</param>
    /// <returns>卡片。</returns>
    static Border ToolCard(ToolInfo t)
    {
        string key = EditorKeyParts("tool." + t.Key)[0];
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Fluent.Vector(t.Icon, 16, Theme.AccentBrush);
        icon.Width = 24;
        head.Children.Add(icon);
        head.Children.Add(new TextBlock
        {
            Text = Loc.T(t.Tip),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        // 没绑键就只写名字：名字后面挂一个空位比什么都不写更乱
        if (key.Length > 0)
            head.Children.Add(new TextBlock
            {
                Text = key,
                FontSize = 11,
                Foreground = Theme.TextDimBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            });
        var card = new Border
        {
            Margin = new Thickness(2),
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(6),
            BorderBrush = Theme.StrokeSoftBrush,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            Child = head,
            ToolTip = Loc.T(t.Help),
        };
        Fluent.ChipHover(card);
        return card;
    }
}
