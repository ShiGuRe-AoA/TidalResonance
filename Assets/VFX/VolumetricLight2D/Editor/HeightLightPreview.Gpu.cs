using TidalResonance.VFX;
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        private bool showGpu;
        private readonly GpuSampler gpu = new GpuSampler();

        private bool SampleGpu => showGpu && panel == Panel.Structure && enabledPreview &&
            lighting.view == 0 && SceneView.lastActiveSceneView && SceneView.lastActiveSceneView.in2DMode;

        private void UpdateGpu()
        {
            if (!SampleGpu)
            {
                gpu.Reset();
                return;
            }
            if (gpu.Poll()) Repaint();
        }

        private void DrawGpu()
        {
            showGpu = EditorGUILayout.Foldout(showGpu, "GPU 性能采样（光影纹理）", true);
            if (!showGpu) return;
            if (!SampleGpu)
            {
                EditorGUILayout.HelpBox("请开启 2D 场景预览，在 Scene 的 2D 模式下选择「合成」。", MessageType.Info);
                return;
            }
            if (gpu.error != null)
            {
                EditorGUILayout.HelpBox(gpu.error, MessageType.Warning);
                if (GUILayout.Button("重新检测 GPU 计时")) gpu.Reset();
                return;
            }
            var frame = gpu.Median;
            if (frame == null)
            {
                EditorGUILayout.LabelField("等待 Scene 渲染和 GPU 时间戳…");
                return;
            }
            string layers = !settings.hierarchicalShadows ? "关闭" : settings.hierarchicalAir && gpu.air ? "地表和散射" : "仅地表";
            EditorGUILayout.LabelField($"{gpu.width} × {gpu.height}  ·  分层{layers}  ·  最近 {gpu.count} 次的中位帧",
                EditorStyles.miniLabel);
            var ms = frame.ms;
            void Row(string label, int index, bool active = true)
            {
                EditorGUILayout.LabelField(label, active ? $"{ms[index]:F3} ms" : "—");
            }
            Row("分层高度场", 0, settings.hierarchicalShadows);
            Row("地表阴影", 1, gpu.soft);
            Row("阴影柔化", 2, gpu.soft);
            Row("空气散射与重建", 3, gpu.air);
            Row("局部雾密度", 4, gpu.localFog);
            Row("云隙透光图", 5, gpu.beams);
            Row("丁达尔光束", 6, gpu.beams);
            Row(gpu.soft ? "光影合成" : "光影合成（含硬阴影）", 7);
            EditorGUILayout.LabelField("光影 GPU 总计", $"{frame.total:F3} ms", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("仅统计光影纹理生成，不含场景渲染、高度场烘焙和最终叠加。横线表示未独立执行。", MessageType.None);
        }

        // One outstanding sample. Poll queries on the render thread without waiting for the GPU.
        private sealed class GpuSampler : HeightLightRenderer.IGpuSampler
        {
            internal sealed class Frame
            {
                internal readonly double[] ms = new double[8];
                internal double total;
            }

            private readonly Frame[] frames = { new Frame(), new Frame(), new Frame(), new Frame(), new Frame() };
            private readonly Frame[] ordered = new Frame[5];
            private readonly double[] values = new double[8];
            private int cursor, token;
            private IntPtr callback;
            private bool pending, recording;
            private double next, deadline;
            internal int count, width, height;
            internal bool soft, air, localFog, beams;
            internal string error;

            internal Frame Median => count == 0 ? null : ordered[count / 2];

            internal void Reset()
            {
                if (token != 0) Native.close(token);
                token = cursor = count = 0;
                pending = recording = false;
                next = 0;
                error = null;
            }

            private void Fail(string message)
            {
                Reset();
                error = message;
            }

            internal bool Poll()
            {
                double now = EditorApplication.timeSinceStartup;
                if (error != null) return false;
                if (pending)
                {
                    int status = Native.read(token, values, values.Length);
                    if (status == 0)
                    {
                        if (now > deadline)
                        {
                            Fail("GPU 时间戳超时，请确认 Scene 窗口可见后重试。");
                            return true;
                        }
                        GL.IssuePluginEvent(callback, token | 9);
                        SceneView.lastActiveSceneView.Repaint();
                        return false;
                    }
                    pending = false;
                    if (status < 0) Fail("GPU 时间戳读取失败，请重新检测。");
                    if (status == 1)
                    {
                        var item = frames[cursor];
                        item.total = 0;
                        for (int i = 0; i < values.Length; i++)
                            item.total += item.ms[i] = values[i];
                        cursor = (cursor + 1) % frames.Length;
                        count = Math.Min(count + 1, frames.Length);
                        Array.Copy(frames, ordered, count);
                        Array.Sort(ordered, 0, count, FrameComparer.Instance);
                    }
                    // A disjoint clock invalidates only the current sample.
                    return true;
                }
                if (now >= next) SceneView.lastActiveSceneView.Repaint();
                return false;
            }

            private sealed class FrameComparer : System.Collections.Generic.IComparer<Frame>
            {
                public static readonly FrameComparer Instance = new FrameComparer();
                public int Compare(Frame a, Frame b) => a.total.CompareTo(b.total);
            }

            public void Begin(RenderTexture texture, bool soften, bool scatter, bool shafts)
            {
                double now = EditorApplication.timeSinceStartup;
                if (error != null || pending || now < next) return;
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                    Application.platform != RuntimePlatform.WindowsEditor || IntPtr.Size != 8)
                {
                    Fail("GPU 计时需要 Windows x64 编辑器和 Direct3D 11。");
                    return;
                }
                if (token == 0)
                {
                    if (!Native.Load())
                    {
                        Fail("未加载 GPU 计时插件。请在项目中运行 Tools/LightGpuTimer/Build.cmd 后重新检测。");
                        return;
                    }
                    if (!texture.IsCreated()) texture.Create();
                    token = Native.open(texture.GetNativeTexturePtr(), out callback);
                    if (token == 0)
                    {
                        Fail("无法创建 DX11 时间戳，请关闭其他计时窗口后重试。");
                        return;
                    }
                }
                if (width != texture.width || height != texture.height || soft != soften || air != scatter || beams != shafts)
                    count = cursor = 0;
                width = texture.width;
                height = texture.height;
                soft = soften;
                air = scatter;
                beams = shafts;
                next = now + .2;
                recording = true;
                Mark(0);
            }

            public void Mark(int index)
            {
                if (recording) GL.IssuePluginEvent(callback, token | index);
            }

            public void CancelIncomplete()
            {
                if (recording) Reset();
            }

            public void Finish(bool fog)
            {
                if (!recording) return;
                Mark(8);
                if (localFog != fog) count = cursor = 0;
                localFog = fog;
                recording = false;
                pending = true;
                deadline = EditorApplication.timeSinceStartup + 5;
            }

            // Keep the module loaded for queued GL events across assembly reloads.
            private static class Native
            {
                [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibrary(string path);
                [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string path);
                [DllImport("kernel32", ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
                internal delegate int Open(IntPtr texture, out IntPtr callback);
                internal delegate int Read(int token, [Out] double[] data, int count);
                internal delegate void Close(int token);
                internal static Open open;
                internal static Read read;
                internal static Close close;

                internal static bool Load()
                {
                    if (open != null) return true;
                    string path = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/LightGpuTimer/LightGpuTimer.dll"));
                    var module = GetModuleHandle(path);
                    if (module == IntPtr.Zero) module = LoadLibrary(path);
                    if (module == IntPtr.Zero) return false;
                    var a = GetProcAddress(module, "OpenTimer");
                    var b = GetProcAddress(module, "ReadTimer");
                    var c = GetProcAddress(module, "CloseTimer");
                    if (a == IntPtr.Zero || b == IntPtr.Zero || c == IntPtr.Zero) return false;
                    read = Marshal.GetDelegateForFunctionPointer<Read>(b);
                    close = Marshal.GetDelegateForFunctionPointer<Close>(c);
                    open = Marshal.GetDelegateForFunctionPointer<Open>(a);
                    return true;
                }
            }
        }
    }
}
