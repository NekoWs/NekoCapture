using System.Buffers.Binary;
using System.Text.Json;
using NekoCapture.Core;
using Sdcb.SimdPaddleOCR;

namespace NekoCapture.OcrWorker;

/// <summary>串行识别同一模型的独立帧。每行返回一个 JSON 结果，父进程关闭输入时退出。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            if (args.Length != 1) throw new ArgumentException("Expected the model directory.");
            using var input = Console.OpenStandardInput();
            var header = new byte[12];
            PaddleOcrAll? engine = null;
            try
            {
                while (input.Read(header, 0, 1) != 0)
                {
                    input.ReadExactly(header.AsSpan(1));
                    if (BinaryPrimitives.ReadInt32LittleEndian(header) != OcrWorkerProtocol.Magic)
                        throw new InvalidDataException("Unknown OCR protocol.");
                    int width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
                    int height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
                    if (width <= 0 || height <= 0 || (long)width * height > OcrWorkerProtocol.MaxPixels)
                        throw new InvalidDataException("Invalid OCR image size.");
                    engine ??= Load(args[0]);
                    Write(Recognize(engine, input, width, height));
                }
            }
            finally { engine?.Dispose(); }
            return 0;
        }
        catch (Exception error)
        {
            Write(new() { Error = error.ToString() });
            return 1;
        }
    }

    static void Write(OcrWorkerResult response)
    {
        Console.WriteLine(JsonSerializer.Serialize(response, OcrWorkerJson.Default.OcrWorkerResult));
        Console.Out.Flush();
    }

    static PaddleOcrAll Load(string directory)
    {
        int threads = Math.Min(4, Environment.ProcessorCount);
        var options = new PaddleOcrOptions
        {
            DetIntraOpThreads = threads, LineWorkerCount = Math.Min(2, threads),
            Detector = new() { Backend = OcrBackend.Cpu, LimitSideLength = 1600, MaxPooledSessions = 1 },
            Classifier = new() { Backend = OcrBackend.Cpu, MaxPooledSessions = 1 },
            Recognizer = new() { Backend = OcrBackend.Cpu, MaxPooledSessions = 1 },
        };
        return PaddleOcrAll.Load(Path.Combine(directory, "det.onnx"), Path.Combine(directory, "cls.onnx"),
            Path.Combine(directory, "rec.onnx"), Path.Combine(directory, "dict.txt"), options);
    }

    static OcrWorkerResult Recognize(PaddleOcrAll engine, Stream input, int width, int height)
    {
        var image = new byte[checked(width * height * 4)];
        input.ReadExactly(image);
        for (int i = 0; i < image.Length; i += 4)
        {
            int alpha = image[i + 3];
            if (alpha == 255) continue;
            for (int channel = 0; channel < 3; channel++) image[i + channel] = (byte)((image[i + channel] * alpha + 255 * (255 - alpha)) / 255);
            image[i + 3] = 255;
        }
        var result = engine.Run(image, width, height, returnCtcAlignment: true, format: ImagePixelFormat.Bgra32);
        Array.Clear(image);
        return new() { Lines = result.Lines.Select(line => new OcrWorkerLine
        {
            Text = line.Text, Confidence = line.RecognitionScore,
            Characters = line.EstimateCharacterBoxes().Select(character => new OcrWorkerCharacter
            {
                Text = character.Text,
                Quad = [character.X1, character.Y1, character.X2, character.Y2,
                    character.X3, character.Y3, character.X4, character.Y4],
            }).ToArray(),
        }).ToArray() };
    }
}
