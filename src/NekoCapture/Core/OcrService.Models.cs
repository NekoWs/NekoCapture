using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.Core;

/// <summary>可选模型的隔离进程通信和逐字坐标映射。</summary>
public static partial class OcrService
{
    // 识别门控只允许一个请求占用进程。每次归还都产生独立的空闲记录，过期回调无法取走在用进程。
    sealed class IdleWorker
    {
        /// <summary>空闲进程已加载的模型。</summary>
        internal OcrModelComponent Model { get; }
        /// <summary>可供下一帧复用的进程。</summary>
        internal Process Process { get; }
        /// <summary>只属于本次空闲期的回收计时器。</summary>
        internal Timer Expiry { get; }

        /// <summary>开始等待同一模型的下一次识别。</summary>
        /// <param name="model">已加载的模型。</param>
        /// <param name="process">刚完成识别的进程。</param>
        internal IdleWorker(OcrModelComponent model, Process process)
        {
            Model = model;
            Process = process;
            Expiry = new Timer(_ => Expire(this), null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
        }
    }

    static readonly object WorkerLock = new();
    static IdleWorker? _idleWorker;

    /// <summary>卸载模型前释放匹配的空闲工作进程，不打断其他模型的请求。</summary>
    /// <param name="model">即将卸载的模型。</param>
    internal static void ReleaseIdleWorker(OcrModelComponent model)
    {
        lock (WorkerLock)
            if (_idleWorker is { } worker && worker.Model == model) Expire(worker);
    }

    static void Expire(IdleWorker worker)
    {
        lock (WorkerLock)
        {
            if (_idleWorker != worker) return;
            _idleWorker = null;
            worker.Expiry.Dispose();
            StopWorker(worker.Process);
        }
    }

    static void KillWorker(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    static void StopWorker(Process process)
    {
        using (process)
        {
            KillWorker(process);
            if (!process.WaitForExit(2000)) Trace.Log("OCR worker exit timed out.");
        }
    }

    static Process GetWorker(OcrModelComponent model, string directory)
    {
        string executable = OcrModelComponent.WorkerPath;
        lock (WorkerLock)
        {
            if (_idleWorker is { } idle)
            {
                _idleWorker = null;
                idle.Expiry.Dispose();
                var start = idle.Process.StartInfo;
                if (idle.Model == model && start.FileName == executable && start.ArgumentList[0] == directory && !idle.Process.HasExited)
                    return idle.Process;
                StopWorker(idle.Process);
            }
        }
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        info.ArgumentList.Add(directory);
        var process = Process.Start(info) ?? throw new InvalidOperationException("OCR worker failed to start.");
        try
        {
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) Trace.Log("OCR worker: " + e.Data); };
            process.BeginErrorReadLine();
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return process;
        }
        catch { StopWorker(process); throw; }
    }

    static async Task<OcrOutcome> RecognizeModelAsync(CapturedFrame frame, bool includeImage, OcrModelComponent model,
        CancellationToken cancellationToken)
    {
        if (!model.Available) return new(OcrStatus.ComponentMissing, "");
        if (frame.W <= 0 || frame.H <= 0 || (long)frame.W * frame.H > OcrWorkerProtocol.MaxPixels
            || (long)frame.W * frame.H * 4 != frame.Bgra.LongLength) return new(OcrStatus.Failed, "");
        await RecognitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var modelLease = await model.AcquireRecognitionAsync(cancellationToken).ConfigureAwait(false);
            if (modelLease == null || model.ModelDirectory is not { } directory) return new(OcrStatus.ComponentMissing, "");
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunModelWorkerAsync(frame, model, directory, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var lines = result.Lines.Where(line => line.Confidence >= 0.35 && !string.IsNullOrWhiteSpace(line.Text))
                .Select(ConvertModelLine).Where(line => line.Words.Count > 0).ToArray();
            string text = string.Join("\n", lines.Select(line => line.Text));
            return new(Classify(text), text) { Lines = lines, Image = includeImage && text.Length > 0 ? BgraImage.ToSource(frame) : null };
        }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Trace.Log(model.Engine + " OCR: " + error);
            return new(OcrStatus.Failed, "");
        }
        finally { RecognitionGate.Release(); }
    }

    static async Task<OcrWorkerResult> RunModelWorkerAsync(CapturedFrame frame, OcrModelComponent model,
        string directory, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var process = GetWorker(model, directory);
        bool cached = false;
        try
        {
            string json;
            // 匿名管道写入可能阻塞，取消时同时结束本请求独占的进程。
            using (token.Register(() => KillWorker(process)))
            {
                var header = new byte[12];
                BinaryPrimitives.WriteInt32LittleEndian(header, OcrWorkerProtocol.Magic);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), frame.W);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), frame.H);
                await process.StandardInput.BaseStream.WriteAsync(header, token).ConfigureAwait(false);
                await process.StandardInput.BaseStream.WriteAsync(frame.Bgra, token).ConfigureAwait(false);
                json = await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false)
                    ?? throw new EndOfStreamException("OCR worker exited without a result.");
            }
            token.ThrowIfCancellationRequested();
            var result = JsonSerializer.Deserialize(json, OcrWorkerJson.Default.OcrWorkerResult);
            if (result == null || result.Error.Length > 0) throw new InvalidDataException(result?.Error);
            process.Refresh();
            if (!process.HasExited && process.WorkingSet64 < 768L * 1024 * 1024)
            {
                lock (WorkerLock) _idleWorker = new IdleWorker(model, process);
                cached = true;
            }
            return result;
        }
        finally { if (!cached) StopWorker(process); }
    }

    static OcrLineInfo ConvertModelLine(OcrWorkerLine line)
    {
        var first = line.Characters.FirstOrDefault(character => character.Quad.Length == 8);
        if (first == null) return new(line.Text, [], 0, new Point());
        double angle = Math.Atan2(first.Quad[3] - first.Quad[1], first.Quad[2] - first.Quad[0]) * 180 / Math.PI;
        var center = new Point(first.Quad[0], first.Quad[1]);
        var inverse = new RotateTransform(-angle, center.X, center.Y);
        var characters = new Dictionary<int, Rect>();
        int search = 0;
        foreach (var character in line.Characters)
        {
            if (character.Quad.Length != 8 || character.Quad.Any(value => !double.IsFinite(value)) || character.Text.Length == 0) continue;
            int start = line.Text.IndexOf(character.Text, search, StringComparison.Ordinal);
            if (start < 0) continue;
            var bounds = Rect.Empty;
            for (int i = 0; i < 8; i += 2)
            {
                var point = inverse.Transform(new Point(character.Quad[i], character.Quad[i + 1]));
                bounds.Union(new Rect(point, new Size()));
            }
            if (bounds.Width > 0 && bounds.Height > 0) characters[start] = bounds;
            search = start + character.Text.Length;
        }
        var words = new List<OcrWordInfo>();
        foreach (Match match in Regex.Matches(line.Text, @"\S+"))
        {
            var boxes = new List<Rect>();
            foreach (int offset in StringInfo.ParseCombiningCharacters(match.Value))
                if (characters.TryGetValue(match.Index + offset, out var box)) boxes.Add(box);
            if (boxes.Count == 0) continue;
            var bounds = boxes.Aggregate(Rect.Empty, (total, box) => Rect.Union(total, box));
            words.Add(new(match.Value, bounds, match.Index) { CharacterBounds = boxes });
        }
        return new(line.Text, words, angle, center);
    }
}
