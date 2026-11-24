using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Jelly3D.AI
{
    /// <summary>
    /// 使用 ONNX Runtime + DirectML 在 Windows 本机 GPU（N/A/I 全系显卡）直接跑 Depth Anything V2 small。
    /// 不再需要 Unity Sentis 烘焙，直接读取原始 .onnx 文件；GPU 不可用时自动回退 CPU。
    /// </summary>
    public sealed class OnnxDepthEstimator : IDepthEstimator
    {
        public const int InputSize = 518;
        static readonly float[] Mean = { 0.485f, 0.456f, 0.406f };
        static readonly float[] Std = { 0.229f, 0.224f, 0.225f };

        readonly string _modelPath;
        readonly SemaphoreSlim _initLock = new(1, 1);
        readonly SemaphoreSlim _runLock = new(1, 1);
        InferenceSession _session;
        string _inputName;
        string _outputName;

        public ModelState State { get; private set; } = ModelState.Checking;
        public string DeviceName { get; private set; } = "";
        public float DownloadProgress { get; private set; }
        public string Error { get; private set; }
        public event Action StateChanged;
        public Func<bool> Paused { get; set; }
        public int Speed { get; set; } = 2;

        public OnnxDepthEstimator(string modelPath = null)
        {
            _modelPath = modelPath ?? AppPaths.DefaultOnnxModel;
            if (!File.Exists(_modelPath)) State = ModelState.Missing;
        }

        void SetState(ModelState s)
        {
            State = s;
            StateChanged?.Invoke();
        }

        public async Task InitializeAsync(CancellationToken ct = default)
        {
            if (State == ModelState.Ready && _session != null) return;
            await _initLock.WaitAsync(ct);
            try
            {
                if (State == ModelState.Ready && _session != null) return;
                if (!File.Exists(_modelPath))
                {
                    Error = $"模型文件不存在：{_modelPath}";
                    SetState(ModelState.Missing);
                    return;
                }

                Error = null;
                SetState(ModelState.Loading);

                await Task.Run(() =>
                {
                    try
                    {
                        var opts = new SessionOptions
                        {
                            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                            EnableMemoryPattern = false,
                            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        };
                        opts.AppendExecutionProvider_DML(0);
                        _session = new InferenceSession(_modelPath, opts);
                        DeviceName = "DirectML GPU";
                    }
                    catch (Exception dmlEx)
                    {
                        AppLog.Warn($"DirectML 初始化失败，回退 CPU：{dmlEx.Message}");
                        var cpuOpts = new SessionOptions
                        {
                            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        };
                        _session = new InferenceSession(_modelPath, cpuOpts);
                        DeviceName = "CPU";
                    }

                    _inputName = _session.InputMetadata.Keys.First();
                    _outputName = _session.OutputMetadata.Keys.First();
                    AppLog.Info($"ONNX 模型已加载 ({DeviceName})：in={_inputName}, out={_outputName}");
                }, ct);

                SetState(ModelState.Ready);
            }
            catch (Exception e)
            {
                Error = e.Message;
                AppLog.Error($"加载模型失败：{e}");
                SetState(ModelState.Error);
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task<DepthMap> EstimateAsync(DecodedImage image, CancellationToken ct, bool urgent)
        {
            await InitializeAsync(ct);
            if (State != ModelState.Ready || _session == null)
                throw new InvalidOperationException(Error ?? "Model not ready");

            // 后台任务在用户拖动窗口或省电模式时温和让步
            if (!urgent)
            {
                while (Paused != null && Paused())
                    await Task.Delay(50, ct);
                if (Speed <= 1)
                    await Task.Delay(120, ct);
                else if (Speed == 2)
                    await Task.Delay(25, ct);
            }

            await _runLock.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                return await Task.Run(() => RunInference(image, ct), ct);
            }
            finally
            {
                _runLock.Release();
            }
        }

        DepthMap RunInference(DecodedImage img, CancellationToken ct)
        {
            const int s = InputSize;
            var tensor = new DenseTensor<float>(new[] { 1, 3, s, s });
            var buf = tensor.Buffer.Span;
            int plane = s * s;

            int srcW = img.Width, srcH = img.Height;
            var rgba = img.Rgba;
            float sx = srcW / (float)s;
            float sy = srcH / (float)s;

            // 双线性缩放 + ImageNet 归一化 → NCHW
            for (int y = 0; y < s; y++)
            {
                float fy = (y + 0.5f) * sy - 0.5f;
                int y0 = Math.Clamp((int)MathF.Floor(fy), 0, srcH - 1);
                int y1 = Math.Min(srcH - 1, y0 + 1);
                float wy = Math.Clamp(fy - y0, 0f, 1f);
                float wy0 = 1f - wy;
                int row0 = y0 * srcW;
                int row1 = y1 * srcW;
                int dstRow = y * s;

                for (int x = 0; x < s; x++)
                {
                    float fx = (x + 0.5f) * sx - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(fx), 0, srcW - 1);
                    int x1 = Math.Min(srcW - 1, x0 + 1);
                    float wx = Math.Clamp(fx - x0, 0f, 1f);
                    float wx0 = 1f - wx;

                    int i00 = (row0 + x0) * 4;
                    int i10 = (row0 + x1) * 4;
                    int i01 = (row1 + x0) * 4;
                    int i11 = (row1 + x1) * 4;

                    float w00 = wx0 * wy0, w10 = wx * wy0, w01 = wx0 * wy, w11 = wx * wy;
                    float r = (rgba[i00] * w00 + rgba[i10] * w10 + rgba[i01] * w01 + rgba[i11] * w11) / 255f;
                    float g = (rgba[i00 + 1] * w00 + rgba[i10 + 1] * w10 + rgba[i01 + 1] * w01 + rgba[i11 + 1] * w11) / 255f;
                    float b = (rgba[i00 + 2] * w00 + rgba[i10 + 2] * w10 + rgba[i01 + 2] * w01 + rgba[i11 + 2] * w11) / 255f;

                    int idx = dstRow + x;
                    buf[idx] = (r - Mean[0]) / Std[0];
                    buf[plane + idx] = (g - Mean[1]) / Std[1];
                    buf[plane * 2 + idx] = (b - Mean[2]) / Std[2];
                }
            }

            ct.ThrowIfCancellationRequested();

            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };
            using var results = _session.Run(inputs);
            var outTensor = results.First().AsTensor<float>();
            var dims = outTensor.Dimensions;
            int outH = dims.Length >= 2 ? dims[dims.Length - 2] : s;
            int outW = dims.Length >= 1 ? dims[dims.Length - 1] : s;

            float[] data = outTensor is DenseTensor<float> dt
                ? dt.Buffer.ToArray()
                : outTensor.ToArray();

            var px = DepthProcessing.FromFloats(data);
            return new DepthMap(outW, outH, px);
        }

        public void Dispose()
        {
            _session?.Dispose();
            _session = null;
            _initLock.Dispose();
            _runLock.Dispose();
        }
    }
}
