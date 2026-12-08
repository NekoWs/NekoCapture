using System.Globalization;
using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

internal static partial class WgcNative
{
    internal sealed partial class Readback
    {
        /// <summary>在捕获设备上将裁剪后的 FP16 scRGB 帧映射为 SDR BGRA 字节。</summary>
        internal sealed class HdrRecording : IDisposable
        {
            private readonly Readback _owner;
            private readonly SetResources _setResources;
            private readonly SetOutputs _setOutputs;
            private readonly SetShader _setShader;
            private readonly Dispatch _dispatch;
            private readonly CopyResource _copyResource;
            private IntPtr _shader, _source, _inputView, _output, _outputView;
            private int _width, _height;

            /// <summary>编译与静图相同的色调映射，并在起录前建立纹理与视图。</summary>
            /// <param name="owner">本会话独占的回读上下文。</param>
            /// <param name="sdrWhiteScale">显示器 SDR 参考白对应的 scRGB 亮度。</param>
            /// <param name="width">初始裁剪宽度。</param>
            /// <param name="height">初始裁剪高度。</param>
            /// <param name="preserveAlpha">窗口捕获保留并还原预乘的透明度，显示器捕获统一不透明。</param>
            internal HdrRecording(Readback owner, float sdrWhiteScale, int width, int height, bool preserveAlpha = false)
            {
                if (!float.IsFinite(sdrWhiteScale) || sdrWhiteScale <= 0)
                    throw new ArgumentOutOfRangeException(nameof(sdrWhiteScale));
                _owner = owner;
                var context = owner._context;
                _setResources = Vtable<SetResources>(context, 67);
                _setOutputs = Vtable<SetOutputs>(context, 68);
                _setShader = Vtable<SetShader>(context, 69);
                _dispatch = Vtable<Dispatch>(context, 41);
                _copyResource = Vtable<CopyResource>(context, 47);
                try
                {
                    string source = Shader.Replace("SDR_EXPOSURE", (1f / sdrWhiteScale).ToString("R", CultureInfo.InvariantCulture))
                        .Replace("SOURCE_ALPHA", preserveAlpha ? "saturate(pixel.a)" : "1.0");
                    _shader = Compile(owner._device, source);
                    EnsureTextures(width, height);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            /// <summary>先在 GPU 裁剪和转换，最终回读每像素四个字节。</summary>
            /// <param name="surface">WGC 的 FP16 scRGB 表面。</param>
            /// <param name="destination">格式为 RGBA8 UNORM 的暂存纹理，依次承载 BGRA 字节。</param>
            /// <param name="region">源帧上的像素范围。</param>
            /// <param name="ready">整个拷贝完成后的通知。</param>
            internal void QueueCopy(object surface, IntPtr destination, RectI region, EventWaitHandle ready)
            {
                EnsureTextures(region.W, region.H);
                _owner.Copy(surface, _source, region);
                var context = _owner._context;
                _setResources(context, 0, 1, ref _inputView);
                _setOutputs(context, 0, 1, ref _outputView, IntPtr.Zero);
                _setShader(context, _shader, IntPtr.Zero, 0);
                _dispatch(context, ((uint)region.W + 15) / 16, ((uint)region.H + 15) / 16, 1);
                IntPtr empty = IntPtr.Zero;
                _setResources(context, 0, 1, ref empty);
                _setOutputs(context, 0, 1, ref empty, IntPtr.Zero);
                _copyResource(context, destination, _output);
                Marshal.ThrowExceptionForHR(_owner._enqueueEvent(_owner._dxgi, ready.SafeWaitHandle));
            }

            private void EnsureTextures(int width, int height)
            {
                if (_width == width && _height == height && _outputView != IntPtr.Zero) return;
                ReleaseTextures();
                var description = new TextureDescription
                {
                    Width = checked((uint)width), Height = checked((uint)height), MipLevels = 1, ArraySize = 1,
                    Format = 10, SampleCount = 1, BindFlags = 8, // R16G16B16A16_FLOAT，SRV
                };
                var device = _owner._device;
                Marshal.ThrowExceptionForHR(_owner._createTexture(device, ref description, IntPtr.Zero, out _source));
                Marshal.ThrowExceptionForHR(Vtable<CreateView>(device, 7)(device, _source, IntPtr.Zero, out _inputView));
                description.Format = 28; // R8G8B8A8_UNORM，着色器按 BGRA 顺序写入。
                description.BindFlags = 128;
                Marshal.ThrowExceptionForHR(_owner._createTexture(device, ref description, IntPtr.Zero, out _output));
                Marshal.ThrowExceptionForHR(Vtable<CreateView>(device, 8)(device, _output, IntPtr.Zero, out _outputView));
                _width = width;
                _height = height;
            }

            private static IntPtr Compile(IntPtr device, string source)
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes(source);
                int hr = D3DCompile(bytes, (nuint)bytes.Length, null, IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0",
                    0, 0, out var code, out var errors);
                try
                {
                    if (hr < 0)
                    {
                        string? reason = errors == IntPtr.Zero ? null :
                            Marshal.PtrToStringAnsi(Vtable<BlobPointer>(errors, 3)(errors));
                        throw new COMException(reason ?? "D3DCompile failed", hr);
                    }
                    var pointer = Vtable<BlobPointer>(code, 3)(code);
                    var size = Vtable<BlobSize>(code, 4)(code);
                    Marshal.ThrowExceptionForHR(Vtable<CreateShader>(device, 18)(device, pointer, size, IntPtr.Zero, out var shader));
                    return shader;
                }
                finally
                {
                    Release(ref errors);
                    Release(ref code);
                }
            }

            private void ReleaseTextures()
            {
                Release(ref _outputView);
                Release(ref _output);
                Release(ref _inputView);
                Release(ref _source);
            }

            private static void Release(ref IntPtr pointer)
            {
                if (pointer == IntPtr.Zero) return;
                Marshal.Release(pointer);
                pointer = IntPtr.Zero;
            }

            /// <summary>释放设备资源，回读上下文由会话独立释放。</summary>
            public void Dispose()
            {
                ReleaseTextures();
                Release(ref _shader);
            }

            private const string Shader = """
                Texture2D<float4> source : register(t0);
                RWTexture2D<unorm float4> target : register(u0);

                float encode(float value)
                {
                    float x = floor(saturate(value) * 4096.0 + 0.5) / 4096.0;
                    return x <= 0.0031308 ? 12.92 * x : 1.055 * pow(x, 1.0 / 2.4) - 0.055;
                }

                [numthreads(16,16,1)]
                void main(uint3 id : SV_DispatchThreadID)
                {
                    uint width, height;
                    target.GetDimensions(width, height);
                    if (id.x >= width || id.y >= height) return;
                    float4 pixel = source.Load(int3(id.xy, 0));
                    pixel = float4(isfinite(pixel.r) ? pixel.r : 0, isfinite(pixel.g) ? pixel.g : 0,
                        isfinite(pixel.b) ? pixel.b : 0, isfinite(pixel.a) ? pixel.a : 0);
                    float alpha = SOURCE_ALPHA;
                    if (alpha < 0.5 / 255.0) { target[id.xy] = 0; return; }
                    float3 color = pixel.rgb * (SDR_EXPOSURE / alpha);
                    float peak = max(color.r, max(color.g, color.b));
                    if (peak > 0.8) color *= (1.0 - 0.04 / (peak - 0.6)) / peak;
                    target[id.xy] = float4(encode(color.b), encode(color.g), encode(color.r),
                        floor(alpha * 255.0 + 0.5) / 255.0);
                }
                """;

            [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
            private static extern int D3DCompile(byte[] source, nuint length, string? name, IntPtr defines, IntPtr include,
                string entry, string profile, uint flags, uint effectsFlags, out IntPtr code, out IntPtr errors);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate IntPtr BlobPointer(IntPtr self);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate nuint BlobSize(IntPtr self);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateShader(IntPtr self, IntPtr code, nuint length, IntPtr linkage, out IntPtr shader);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateView(IntPtr self, IntPtr resource, IntPtr description, out IntPtr view);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void SetResources(IntPtr self, uint slot, uint count, ref IntPtr view);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void SetOutputs(IntPtr self, uint slot, uint count, ref IntPtr view, IntPtr initialCounts);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void SetShader(IntPtr self, IntPtr shader, IntPtr instances, uint count);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void Dispatch(IntPtr self, uint x, uint y, uint z);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void CopyResource(IntPtr self, IntPtr destination, IntPtr source);
        }
    }
}
