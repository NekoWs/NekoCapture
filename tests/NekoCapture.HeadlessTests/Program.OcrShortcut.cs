using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GestureCore;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>从触发页创建并录入选区识别快捷键，验证动作顺序、取消和全文交接。</summary>
static partial class Program
{
    static void TestOcrShortcut()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var original = settings.Current.Gestures;
        bool preview = settings.Current.OcrShowResult;
        string language = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        bool paused = HotkeyManager.Paused;
        try
        {
            foreach (var locale in new[] { Loc.PrefZh, Loc.PrefEn })
            {
                Loc.Apply(locale);
                settings.Mutate(s => { s.Gestures = GestureConfig.CreateCurrentDefaults(); s.OcrShowResult = true; });
                var window = new SettingsWindow(settings, animateEntrance: false);
                try
                {
                    window.Build("hotkeys");
                    var root = (FrameworkElement)window.Content;
                    var previewImage = RenderIcons(root, 700, 590);
                    BgraImage.SavePng(BgraImage.FromSource(previewImage)!, Path.Combine(_output, $"ocr-shortcut-{locale}.png"));
                    var add = VisualChildren(root).OfType<Button>().Single(b => Equals(b.Tag, "settings-add-ocr-copy"));
                    int count = settings.Current.Gestures.Bindings.Count;
                    Click(add);
                    RenderIcons(root, 700, 590);
                    var binding = settings.Current.Gestures.Bindings.Last();
                    Require(binding.Chord == "" && settings.Current.Gestures.Bindings.Count == count + 1,
                        "A new OCR shortcut must leave existing keys in place and wait for the user to record a chord.");
                    var box = VisualChildren(root).OfType<ChordCaptureBox>().Single();
                    box.BeginCapture();
                    var feed = HotkeyManager.CaptureSink!;
                    foreach (uint key in new uint[] { 0x5b, 0x10, 0x11, 0x12, 0x4f })
                        feed(key, key is 0x11 or 0x12 or 0x4f, ModifierKeys.None, 0);
                    AwaitFrame(() => !box.Capturing && binding.Chord.Length > 0);
                    var saved = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsService.FilePath))!;
                    Require(saved.OcrShowResult, "Creating a direct-copy shortcut must not change the global preview setting.");
                    CheckOcrBinding(saved.Gestures, binding.Id);
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            HotkeyManager.CaptureSink = null;
            HotkeyManager.Paused = paused;
            Loc.Apply(language);
            settings.Mutate(s => { s.Gestures = original; s.OcrShowResult = preview; });
        }
    }

    static void CheckOcrBinding(GestureConfig config, string id)
    {
        var binding = config.Bindings.Single(b => b.Id == id);
        var log = new TriggerLog();
        var engine = new GestureEngine(log);
        engine.SetBindings(config.ToBindings());
        var mods = ModifierKeys.Control | ModifierKeys.Alt;
        engine.OnKeyDown(0x4f, mods, 0);
        engine.OnKeyUp(0x4f, mods, 50);
        Require(log.Events.SequenceEqual(new[] { TriggerKind.Chord }), "The saved chord must trigger exactly once.");
        var graph = config.BindingGraph(binding);
        var selection = graph.Node(graph.Flow(binding.EntryId)!.Steps.Single())!;
        Require(graph.IsValid(binding.EntryId) && selection.Action == GestureActions.Select && !selection.RecordMode
            && !selection.ShowModeSwitch && selection.Branches[BehaviorPorts.Record].Count == 0
            && graph.Node(selection.Branches[BehaviorPorts.Still].Single())!.Action == GestureActions.OcrCopyAll,
            "Selection must route directly to OCR copy without recording or an extra clipboard step.");

        var confirmation = new TaskCompletionSource<bool>();
        int writes = 0;
        Task<bool> Write(string text)
        {
            Require(text == "第一行\nsecond", "Copy the full normalized text, including all lines.");
            writes++;
            return confirmation.Task;
        }
        Task<bool> Run(string port, OcrStatus status) => BehaviorRunner.RunAsync(graph, binding.EntryId, async node =>
        {
            if (node.Action == GestureActions.Select) return port;
            Require(node.Action == GestureActions.OcrCopyAll, "Unexpected extra action.");
            var outcome = new OcrOutcome(status, status == OcrStatus.Success ? "第一行  \r\nsecond\n" : "");
            var delivery = await OcrService.DeliverAsync(outcome, false, Write);
            return delivery.Text != null ? BehaviorPorts.Done : BehaviorPorts.Failed;
        });
        Require(!Run(BehaviorPorts.Cancel, OcrStatus.Success).GetAwaiter().GetResult()
            && !Run(BehaviorPorts.Still, OcrStatus.Empty).GetAwaiter().GetResult()
            && !Run(BehaviorPorts.Still, OcrStatus.Failed).GetAwaiter().GetResult() && writes == 0,
            "Cancellation, empty recognition and failure must not write to the clipboard.");
        var pending = Run(BehaviorPorts.Still, OcrStatus.Success);
        Require(writes == 1 && !pending.IsCompleted, "Do not finish the behavior before clipboard confirmation.");
        confirmation.SetResult(true);
        AwaitFrame(() => pending.IsCompleted);
        Require(pending.GetAwaiter().GetResult() && writes == 1, "The shortcut should perform a single confirmed write.");
        var rejected = OcrService.DeliverAsync(new(OcrStatus.Success, "text"), false, _ => Task.FromResult(false)).Result;
        Require(rejected.Text == null && rejected.Message == Loc.T(K.Common.ClipboardUnavailable),
            "A failed write must not report success.");
        int count = config.Bindings.Count;
        while (config.Graph.Flows.Count < BehaviorGraph.MaxFlows) config.Graph.Flows.Add(new BehaviorFlow());
        Require(config.AddOcrCopyShortcut() == null && config.Bindings.Count == count, "Do not create a partial flow at capacity.");
    }
}
