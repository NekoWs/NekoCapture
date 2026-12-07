using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NekoCapture.Updates;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestUpdateDelta()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_output, "delta-base")).FullName;
        var random = new Random(123);
        var original = new byte[4096]; random.NextBytes(original);
        byte[] target = [.. original[..1200], 1, 2, 3, .. original[1200..], 4, 5];
        byte[] stable = [10, 20, 30];
        byte[] added = [70, 80, 90];
        var setup = new byte[2048]; random.NextBytes(setup);
        var full = new byte[16384]; random.NextBytes(full);
        File.WriteAllBytes(Path.Combine(folder, "app.dll"), original);
        File.WriteAllBytes(Path.Combine(folder, "stable.txt"), stable);
        File.WriteAllText(Path.Combine(folder, "removed.txt"), "removed");

        byte[] patch = UpdateDeltaCodec.Create(original, target);
        Require(patch.Length < target.Length / 2, "A small insertion must reuse the base bytes.");
        byte[] package;
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var files = new[]
                {
                    new { path = "app.dll", length = target.Length, sha256 = Hash(target), mode = "patch", baseLength = original.Length, baseSha256 = Hash(original) },
                    new { path = "stable.txt", length = stable.Length, sha256 = Hash(stable), mode = "copy", baseLength = stable.Length, baseSha256 = Hash(stable) },
                    new { path = "assets/new.txt", length = added.Length, sha256 = Hash(added), mode = "full", baseLength = 0, baseSha256 = "" },
                };
                Add("setup.exe", setup);
                Add("delta.json", JsonSerializer.SerializeToUtf8Bytes(new { files }));
                Add("data/0", patch);
                Add("data/2", added);

                void Add(string name, byte[] bytes)
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(bytes);
                }
            }
            package = buffer.ToArray();
        }

        var delta = new UpdateDeltaRelease("0.9.43", package.Length, Hash(package), setup.Length, Hash(setup));
        var release = new UpdateRelease("0.9.44", "NekoCapture-Setup-0.9.44-x64.exe", full.Length, Hash(full)) { Delta = delta };
        var urls = new List<string>();
        bool failDelta = false, cancelDelta = false;
        using var cancellation = new CancellationTokenSource();
        var progress = new Progress<(long Done, long Total)>();
        var ready = Prepare("0.9.43");
        try
        {
            Require(ready.IsDelta && urls.Count == 1 && urls[0].EndsWith(".zip", StringComparison.Ordinal),
                "The adjacent version must only fetch the incremental archive.");
            using var zip = ZipFile.OpenRead(Path.Combine(Path.GetDirectoryName(ready.Path)!, "payload.zip"));
            Require(zip.Entries.Count == 3, "The staged payload must omit removed files.");
            Check("app.dll", target);
            Check("stable.txt", stable);
            Check("assets/new.txt", added);

            void Check(string name, byte[] expected)
            {
                using var entry = zip.GetEntry(name)!.Open();
                using var bytes = new MemoryStream();
                entry.CopyTo(bytes);
                Require(bytes.ToArray().SequenceEqual(expected), $"Incorrect reconstructed bytes for {name}.");
            }
        }
        finally { ready.Finish(false); }

        CheckFull("0.9.42", 1);
        failDelta = true;
        CheckFull("0.9.43", 2);
        failDelta = false;
        original[0] ^= 1;
        File.WriteAllBytes(Path.Combine(folder, "app.dll"), original);
        CheckFull("0.9.43", 2);

        urls.Clear();
        cancelDelta = true;
        try { Prepare("0.9.43"); throw new InvalidOperationException("Cancellation must stop the update."); }
        catch (OperationCanceledException) { Require(urls.Count == 1, "Cancellation must not fetch the full installer."); }

        UpdatePreparation.Ready Prepare(string version) => UpdatePreparation.PrepareAsync(release,
            UpdateDeltaPackage.ForVersion(release, version), folder, progress, cancellation.Token, Fetch).GetAwaiter().GetResult();

        Task<string> Fetch(string url, string path, long length, string sha256, IProgress<long> sink, CancellationToken token)
        {
            urls.Add(url);
            bool incremental = url.EndsWith(".zip", StringComparison.Ordinal);
            if (incremental && cancelDelta) { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
            if (incremental && failDelta) throw new IOException("Simulated unavailable delta");
            byte[] file = incremental ? package : full;
            Require(length == file.Length && sha256 == Hash(file), "Fetch must use signed metadata for the chosen attachment.");
            File.WriteAllBytes(path, file);
            sink.Report(file.Length);
            return Task.FromResult(path);
        }

        void CheckFull(string version, int count)
        {
            urls.Clear();
            var fullReady = Prepare(version);
            try
            {
                Require(!fullReady.IsDelta && urls.Count == count && urls[^1] == release.DownloadUrl,
                    "Skipped versions and failed incremental attempts must fetch the full installer.");
            }
            finally { fullReady.Finish(false); }
        }

        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
