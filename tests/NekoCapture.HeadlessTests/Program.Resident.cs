using System.IO;
using System.Runtime.CompilerServices;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>隔离配置下验证空闲保存与并发产物交接。</summary>
static partial class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lastStill")]
    private static extern ref LastStill LastScreenshot(CaptureController controller);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set__lastSequence")]
    private static extern void SetRecording(CaptureController controller, CapturedSequence? video);

    private static void TestResidentIdle()
    {
        var settings = new SettingsService();
        settings.Current.HotkeyBoost = true;
        using var controller = new CaptureController(settings);
        var still = LastScreenshot(controller);
        var region = new RectI(3, 5, 2, 1);
        var first = HistoryFrame(127, 0);
        var second = HistoryFrame(63, 0);
        string sessionPath = Path.Combine(SettingsService.Dir, "resident-session.json");
        controller.RestoreResidentSession();
        still.Set(first, region, "Synthetic", windowCapture: true);
        var saving = controller.SaveResidentSessionAsync(idle: true);
        still.Set(second, region, "Synthetic", windowCapture: true);
        WaitSaved(saving);
        var prior = CaptureController.ResidentFiles().Single();
        WaitSaved(controller.SaveResidentSessionAsync(idle: true));
        var current = CaptureController.ResidentFiles().Single();
        Require(current != prior && !File.Exists(prior), "保存期间发生的替换必须在下次空闲时写入。");

        using (File.Open(sessionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Require(controller.SaveResidentSessionAsync(idle: true).IsCompletedSuccessfully,
                "产物相同时空闲检查不得打开或重写会话文件。");
            controller.ReleaseResidentBuffers();
            Require(ReferenceEquals(still.LoadedFrame, second), "加速时应保留现有产物，不依赖磁盘恢复。");
        }

        using var spool = new FrameSpool();
        spool.Add(first);
        using var reader = spool.OpenReader();
        SetRecording(controller, HistorySequence(reader));
        var commit = controller.SaveResidentSessionAsync(idle: true);
        SetRecording(controller, null);
        reader.Dispose();
        WaitSaved(commit);
        var saved = CaptureController.ResidentFiles();
        Require(saved.Contains(current) && saved.Contains(spool.Path) && File.Exists(spool.Path),
            "保存持有独立录制租约，视频变化时沿用已保存的截图。");
        using (var restarted = new CaptureController(settings))
        {
            restarted.RestoreResidentSession();
            Require(restarted.HasLastVideo && restarted.HasLastStill, "重启后应能恢复截图和录制。");
        }
        WaitSaved(controller.SaveResidentSessionAsync(idle: true));
        Require(!File.Exists(spool.Path), "下一次保存应清理已被替换的录制。");

        settings.Current.HotkeyBoost = false;
        using (File.Open(sessionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            WaitSaved(controller.SaveResidentSessionAsync(idle: true));
            controller.ReleaseResidentBuffers();
        }
        Require(still.LoadedFrame == null && still.TryGet(out var lazy, out var bounds, out var device)
            && lazy.Bgra.SequenceEqual(second.Bgra) && bounds.Equals(region) && device == "Synthetic" && still.WindowCapture,
            "关闭加速后应能惰性读回最近截图、位置和透明度。");

        still.Set(first, region, "Synthetic");
        using (File.Open(sessionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failed = controller.SaveResidentSessionAsync(idle: true);
            AwaitFrame(() => failed.IsCompleted);
            Require(failed.Exception?.GetBaseException() is IOException or UnauthorizedAccessException,
                $"独占会话文件时应报告写入失败。{failed.Status} {failed.Exception}");
        }
        Require(CaptureController.ResidentFiles().Single() == current && File.Exists(current),
            "发布失败时上一份会话必须仍然可读。");
        WaitSaved(controller.SaveResidentSessionAsync(idle: true));
        Require(CaptureController.ResidentFiles().Single() != current && !File.Exists(current),
            "保存失败后必须重新尝试。");

        static void WaitSaved(Task task)
        {
            AwaitFrame(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
    }
}
