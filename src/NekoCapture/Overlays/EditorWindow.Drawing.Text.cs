using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NekoCapture.Core;
using NekoCapture.Drawing;

namespace NekoCapture.Overlays;

/// <summary>文字标注的草稿、输入法组合和视口内定位。</summary>
public sealed partial class EditorWindow
{
    readonly Canvas _textLayer = new();
    TextBox? _textInput;
    Annotation? _textEditing;
    Annotation? _textDraft;
    bool _textEnterRepeat;

    Point NormToDisp((float X, float Y) n) => new(_imgRect.X + n.X * _imgRect.Width, _imgRect.Y + n.Y * _imgRect.Height);

    Annotation? HitText(Point pointer)
    {
        for (int i = _annEls.Count - 1; i >= 0; i--)
        {
            var (element, annotation) = _annEls[i];
            if (annotation.Kind != AnnKind.Text) continue;
            var bounds = new Rect(Canvas.GetLeft(element), Canvas.GetTop(element),
                Math.Max(8, element.RenderSize.Width), Math.Max(8, element.RenderSize.Height));
            if (bounds.Contains(pointer)) return annotation;
        }
        return null;
    }

    /// <summary>在可见图像内开始文字输入，命中已有标注时编辑该标注。</summary>
    /// <param name="pointer">视口中按下的位置，单位为 DIP。</param>
    internal void BeginTextInputAt(Point pointer)
    {
        CommitTextInput();
        if (!CropBounds.Contains(pointer)) return;
        _textEditing = HitText(pointer);
        var color = CurColor;
        var draft = _textEditing?.WithStyle(null, null)
            ?? MakeAnn(AnnKind.Text, Color.FromRgb(color.R, color.G, color.B), CurWidth, [Norm(pointer)]);
        _textDraft = draft;
        var ink = Color.FromRgb(draft.Color.R, draft.Color.G, draft.Color.B);
        var background = Fluent.ContrastRatio(ink, Colors.White) >= Fluent.ContrastRatio(ink, Colors.Black)
            ? Colors.White : Colors.Black;
        var inkBrush = new SolidColorBrush(ink);
        string hint = Loc.T(K.Editor.TextInputHelp);
        var box = Fluent.Ui(new TextBox
        {
            Text = draft.Text,
            FontWeight = FontWeights.Bold,
            Foreground = inkBrush,
            CaretBrush = inkBrush,
            Background = new SolidColorBrush(background),
            BorderBrush = Theme.AccentBrush,
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(5, 2, 5, 2),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            ToolTip = hint,
        });
        AutomationProperties.SetName(box, Loc.T(K.Tools.TextTip));
        AutomationProperties.SetHelpText(box, hint);

        bool composing = false;
        var start = new TextCompositionEventHandler((_, _) => composing = true);
        box.AddHandler(TextCompositionManager.PreviewTextInputStartEvent, start, handledEventsToo: true);
        box.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, start, handledEventsToo: true);
        box.AddHandler(TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler((_, _) => composing = false), handledEventsToo: true);
        box.LostKeyboardFocus += (_, _) => composing = false;
        box.PreviewKeyDown += (_, e) =>
        {
            if (!ReferenceEquals(_textInput, box) || composing || e.KeyboardDevice.Modifiers != ModifierKeys.None
                || e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            bool commit = e.Key == Key.Enter;
            _textEnterRepeat = commit;
            FinishTextInput(commit);
        };
        box.LostFocus += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // 合成文字由 WPF 在焦点事件中收尾，等输入路由结束再读取文本。
            if (!_userClosed && ReferenceEquals(_textInput, box) && !box.IsFocused) CommitTextInput();
        });
        box.SizeChanged += (_, _) => PositionTextInput();
        _textInput = box;
        RedrawAnns();
        _textLayer.Children.Add(box);
        PositionTextInput();
        box.Focus();
        box.SelectAll();
    }

    double AnnotationTextSize(float thickness)
    {
        var frame = Cur();
        double scale = Math.Max(0.05, _imgRect.Width / Math.Max(1, frame.W));
        return Math.Clamp(AnnFont.BakePx(thickness, frame.W, frame.H) * scale, 8, 400);
    }

    void PositionTextInput()
    {
        if (_textInput is not { } box || _textDraft is not { } draft) return;
        double width = _viewGrid.ActualWidth;
        double height = _viewGrid.ActualHeight;
        box.MaxWidth = Math.Min(width, 640);
        box.MinWidth = Math.Min(width, 120);
        box.MaxHeight = height;
        // 一行输入含边框须能容纳在视口内，画布上的文字字号独立按实际倍率计算。
        double fontLimit = Math.Max(8, Math.Min(width, height - 7) * 0.7);
        box.FontSize = Math.Min(AnnotationTextSize(draft.Thickness), fontLimit);
        var anchor = NormToDisp(draft.Points[0]);
        double left = Math.Clamp(anchor.X - box.BorderThickness.Left - box.Padding.Left, 0,
            Math.Max(0, width - Math.Clamp(box.ActualWidth, box.MinWidth, box.MaxWidth)));
        double top = Math.Clamp(anchor.Y - box.BorderThickness.Top - box.Padding.Top, 0,
            Math.Max(0, height - Math.Min(height, box.ActualHeight)));
        Canvas.SetLeft(box, left);
        Canvas.SetTop(box, top);
    }

    void CommitTextInput() => FinishTextInput(commit: true);

    void FinishTextInput(bool commit)
    {
        if (_textInput is not { } box || _textDraft is not { } draft) return;
        var editing = _textEditing;
        // 移焦点会触发输入法与焦点回调，先结束本次输入的所有权。
        _textInput = null;
        _textEditing = null;
        _textDraft = null;
        if (box.IsKeyboardFocusWithin) Focus();
        string text = commit ? box.Text.Trim() : "";
        _textLayer.Children.Remove(box);
        if (text.Length > 0)
        {
            draft.Text = text;
            if (editing == null)
            {
                CommitAnn(draft);
                return;
            }
            if (text != editing.Text && _anns.Replace(editing, draft))
            {
                _order.AnnAdded();
                RefreshUndo();
            }
        }
        if (editing != null) RedrawAnns();
    }
}
