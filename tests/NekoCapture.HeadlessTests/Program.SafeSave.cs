using System.IO;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestSafeSave()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_output, "safe-save")).FullName;
        string still = Path.Combine(folder, "Screenshot.01.PNG");
        string png = Loc.T(K.Common.PngImagePng) + "|" + Loc.T(K.Common.HdrPngImagePng);
        string recording = Loc.T(K.Editor.Mp4VideoMp4WebmVideo);
        Require(SaveService.HasSaveExtension(still, png), "Multiple periods and upper-case PNG must retain the typed path.");
        foreach (string extension in new[] { ".gif", ".MP4", ".WebM" })
            Require(SaveService.HasSaveExtension("recording" + extension, recording), "All offered recording extensions must be accepted.");
        foreach (string wrong in new[] { "Screenshot", "Screenshot.", "Screenshot.png.txt", "Screenshot.txt:stream.png", "Screenshot.png " })
            Require(!SaveService.HasSaveExtension(wrong, png), "An unsupported filename cannot be silently changed to PNG.");
        Require(!SaveService.HasSaveExtension("recording.mp4", "GIF|*.gif"), "An unavailable codec must not accept its extension.");

        foreach (bool mp4 in new[] { false, true })
        foreach (bool webm in new[] { false, true })
        foreach (var preferred in new[] { RecordFormat.Gif, RecordFormat.Mp4, RecordFormat.WebM })
        {
            var (filter, selected) = SaveService.RecordingFilter(preferred, (mp4, webm));
            string extension = preferred == RecordFormat.Mp4 && mp4 ? "*.mp4" :
                preferred == RecordFormat.WebM && webm ? "*.webm" : "*.gif";
            Require(SaveService.HasSaveExtension("test.mp4", filter) == mp4
                && SaveService.HasSaveExtension("test.webm", filter) == webm
                && SaveService.HasSaveExtension("test.gif", filter)
                && filter.Split('|')[selected * 2 - 1] == extension,
                "The dialog must only offer available formats and select GIF if the preferred encoder is missing.");
        }
        RequireFailure<OperationCanceledException>(() =>
            SaveService.VideoFormatsAsync(new CancellationToken(true)).GetAwaiter().GetResult());

        var empty = SaveService.InspectTarget(still);
        byte[] existing = [12, 34, 56];
        File.WriteAllBytes(still, existing);
        var confirmed = SaveService.InspectTarget(still);
        RequireFailure<SaveService.SaveConflictException>(() => SaveService.WriteSaveTarget(empty,
            path => File.WriteAllBytes(path, [78])));
        RequireExistingBytes();

        RequireFailure<InvalidDataException>(() => SaveService.WriteSaveTarget(confirmed, path =>
        {
            File.WriteAllBytes(path, [78]);
            throw new InvalidDataException("Test partial encode");
        }));
        RequireExistingBytes();

        using var cancellation = new CancellationTokenSource();
        RequireFailure<OperationCanceledException>(() => SaveService.WriteSaveTarget(confirmed, path =>
        {
            File.WriteAllBytes(path, [78]);
            cancellation.Cancel();
        }, cancellation.Token));
        RequireExistingBytes();

        bool blocked = false;
        using (File.Open(still, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { SaveService.WriteSaveTarget(confirmed, path => File.WriteAllBytes(path, [78])); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { blocked = true; }
        }
        Require(blocked, "A locked destination must reject the replacement.");
        RequireExistingBytes();

        var anotherWindow = SaveService.InspectTarget(still);
        SaveService.WriteSaveTarget(anotherWindow, path => File.WriteAllBytes(path, [91, 92, 93]));
        existing = [91, 92, 93];
        RequireFailure<SaveService.SaveConflictException>(() => SaveService.WriteSaveTarget(confirmed,
            path => File.WriteAllBytes(path, [51, 52, 53])));
        RequireExistingBytes();
        confirmed = SaveService.InspectTarget(still);
        RequireFailure<SaveService.SaveConflictException>(() => SaveService.WriteSaveTarget(confirmed, path =>
        {
            File.WriteAllBytes(path, [78]);
            File.WriteAllBytes(still, [113, 114, 115, 116]);
        }));
        existing = [113, 114, 115, 116];
        RequireExistingBytes();
        confirmed = SaveService.InspectTarget(still);
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        SaveService.WriteSaveTarget(confirmed, path => SaveService.WriteStillPng(Frame(3, 2, 0), path, hdr: false));
        Require(File.ReadAllBytes(still).AsSpan().StartsWith(signature), "An approved replacement must publish the complete PNG at the exact path.");
        Require(Directory.GetFiles(folder).SequenceEqual([still]), "Saving must retain the selected filename and leave no staging files.");

        void RequireExistingBytes()
        {
            Require(File.ReadAllBytes(still).SequenceEqual(existing), "An unapproved, failed or cancelled save must preserve the target.");
            Require(Directory.GetFiles(folder).SequenceEqual([still]), "An unsuccessful save must remove the staging file.");
        }

        static void RequireFailure<T>(Action save) where T : Exception
        {
            try { save(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name} while saving.");
        }
    }
}
