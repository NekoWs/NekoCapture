using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>按上下文推荐下一步，搜索覆盖动作名、中英文用途和常用说法。</summary>
public sealed partial class SettingsWindow
{
    private string[] SuggestedActions(BehaviorGraph graph, List<string> steps, BehaviorNode? owner)
    {
        string[] actions = steps.Select(id => graph.Node(id)?.Action ?? "").ToArray();
        // 提示、复制和保存并不消耗捕获结果，按前面最近的产物推荐尚未添加的动作。
        string? last = actions.LastOrDefault(action => action is not (GestureActions.NotifyToast or GestureActions.SaveResult
            or GestureActions.SavePng or GestureActions.CopyLast or GestureActions.PinSelection));
        string[] suggested = last == null && owner != null
            ? _behaviorBranchPort switch
            {
                BehaviorPorts.Still => [GestureActions.GrabStill, GestureActions.OcrCopyAll, GestureActions.ScrollCapture],
                BehaviorPorts.Record => [GestureActions.RecordStart],
                BehaviorPorts.Failed or BehaviorPorts.Cancel => [GestureActions.NotifyToast, GestureActions.CallBehavior],
                BehaviorPorts.Started => [GestureActions.NotifyToast],
                BehaviorPorts.Saved => [GestureActions.CopyLast, GestureActions.SaveResult],
                BehaviorPorts.Closed => [GestureActions.NotifyToast, GestureActions.CallBehavior],
                _ => AfterAction(owner.Action),
            }
            : AfterAction(last);
        if (steps.LastOrDefault() is { } tail && graph.Node(tail) is { } step
            && step.Branches.GetValueOrDefault(DefaultPort(step)) is { Count: > 0 })
            return [];
        return suggested.Where(action => !actions.Contains(action)
            && !(action == GestureActions.SaveResult && actions.Contains(GestureActions.SavePng))).ToArray();
    }

    private static string[] AfterAction(string? action) => action switch
    {
        null => [GestureActions.Select, GestureActions.CaptureFrame, GestureActions.ReadClipboardImage],
        GestureActions.SelectOnly or GestureActions.RequireStored or GestureActions.StoredScope =>
            [GestureActions.GrabStill, GestureActions.RecordStart, GestureActions.ScrollCapture, GestureActions.OcrCopyAll],
        GestureActions.RecordStart or GestureActions.RecordToggle or GestureActions.RecordStop =>
            [GestureActions.EditLastVideo, GestureActions.SaveResult, GestureActions.CopyLast],
        GestureActions.Select => [GestureActions.EditResult, GestureActions.SaveResult, GestureActions.CopyLast],
        GestureActions.GrabStill or GestureActions.CaptureFrame or GestureActions.GrabWindow
            or GestureActions.ReadClipboardImage or GestureActions.ScrollCapture or GestureActions.DelayedCapture =>
            [GestureActions.CopyLast, GestureActions.SaveResult, GestureActions.EditResult, GestureActions.PinSelection, GestureActions.NotifyToast],
        _ => [GestureActions.NotifyToast, GestureActions.CallBehavior],
    };

    private static Str ActionGroup(string name) => name switch
    {
        GestureActions.Select or GestureActions.SelectOnly or GestureActions.StoredScope or GestureActions.RequireStored
            or GestureActions.ClearRegion or GestureActions.GrabStill or GestureActions.GrabWindow or GestureActions.CaptureFrame
            or GestureActions.ScrollCapture or GestureActions.DelayedCapture => K.Behaviors.PickRegion,
        GestureActions.RecordStart or GestureActions.RecordStop or GestureActions.RecordToggle => K.Behaviors.PickRecord,
        GestureActions.EditResult or GestureActions.EditLastStill or GestureActions.EditLastVideo or GestureActions.OcrSelection
            or GestureActions.OcrCopyAll or GestureActions.ReadClipboardImage => K.Behaviors.PickProcess,
        GestureActions.SavePng or GestureActions.SaveResult or GestureActions.CopyLast or GestureActions.PinSelection
            or GestureActions.NotifyToast => K.Behaviors.PickOutput,
        _ => K.Behaviors.PickTools,
    };

    private static Str ActionSynonyms(string name) => name switch
    {
        GestureActions.OcrSelection or GestureActions.OcrCopyAll => K.Behaviors.MatchOcr,
        GestureActions.RecordStart or GestureActions.RecordStop or GestureActions.RecordToggle or GestureActions.EditLastVideo
            => K.Behaviors.MatchVideo,
        GestureActions.SavePng or GestureActions.SaveResult => K.Behaviors.MatchSave,
        GestureActions.PinSelection => K.Behaviors.MatchPin,
        _ => Str.Empty,
    };

    sealed partial class ChainEditor
    {
        /// <summary>按相关度重建动作列表，返回与键盘确认一致的实际顺序。</summary>
        /// <param name="list">候选列表。</param>
        /// <param name="query">输入的关键词。</param>
        /// <param name="apply">选择动作时的回调。</param>
        /// <returns>已显示的动作。</returns>
        internal GestureAction[] ShowChoices(StackPanel list, string query, Action<GestureAction> apply)
        {
            list.Children.Clear();
            string[] words = FoldFullWidth(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeSettingsQuery).Where(word => word.Length != 0).ToArray();
            var recommended = _suggest?.Invoke() ?? [];
            int Rank(GestureAction action)
            {
                var alias = ActionSynonyms(action.Name);
                string label = NormalizeSettingsQuery(action.Label);
                string terms = NormalizeSettingsQuery($"{action.SearchTerms} {alias.Zh} {alias.En}");
                int score = 0;
                foreach (string word in words)
                {
                    if (!terms.Contains(word)) return -1;
                    score += label == word ? 12 : label.StartsWith(word) ? 8 : label.Contains(word) ? 6 : 1;
                }
                return score;
            }
            var choices = _candidates(_get().Length).Select(action => (Action: action, Score: Rank(action)))
                .Where(item => item.Score >= 0).OrderByDescending(item => item.Score)
                .ThenBy(item => Array.IndexOf(recommended, item.Action.Name) switch { -1 => int.MaxValue, var rank => rank })
                .Select(item => item.Action);
            var matches = new List<GestureAction>();
            foreach (var group in choices.GroupBy(item => words.Length > 0 ? Str.Empty
                : recommended.Contains(item.Name) ? K.Behaviors.Recommend : ActionGroup(item.Name)))
            {
                if (group.Key != Str.Empty)
                {
                    var header = WorkflowNote(Loc.T(group.Key));
                    header.FontWeight = FontWeights.SemiBold;
                    header.Margin = new Thickness(10, 8, 4, 3);
                    list.Children.Add(header);
                }
                foreach (var action in group)
                {
                    matches.Add(action);
                    var button = PickerItem(action, () => apply(action));
                    button.Tag = "action:" + action.Name;
                    button.VerticalContentAlignment = VerticalAlignment.Center;
                    AutomationProperties.SetHelpText(button, action.Description);
                    list.Children.Add(button);
                }
            }
            if (matches.Count == 0)
            {
                var empty = WorkflowHeading(Loc.T(K.Behaviors.NoMatchingActions));
                empty.Margin = new Thickness(8);
                list.Children.Add(empty);
            }
            return matches.ToArray();
        }
    }
}
