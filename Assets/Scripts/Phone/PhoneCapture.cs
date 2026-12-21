using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TidalResonance.Phone
{
    // Copy only the world camera, after lighting and before the overlay canvases.
    internal sealed class PhoneCapture : ScriptableRenderPass, IDisposable
    {
        private Camera source;
        private RenderTexture frame;
        public bool Ready => frame != null;

        public PhoneCapture(Camera camera)
        {
            source = camera;
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            ConfigureInput(ScriptableRenderPassInput.Color);
            RenderPipelineManager.beginCameraRendering += Enqueue;
        }

        private void Enqueue(ScriptableRenderContext context, Camera camera)
        {
            if (camera != source) return;
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            var data = renderingData.cameraData;
            if (!source || data.camera != source || Ready) return;
            frame = RenderTexture.GetTemporary(data.cameraTargetDescriptor.width,
                data.cameraTargetDescriptor.height, 0, RenderTextureFormat.ARGB32);
            var cmd = CommandBufferPool.Get("XiaoHe shutter");
            try
            {
                cmd.Blit(data.renderer.cameraColorTargetHandle.nameID, frame);
                context.ExecuteCommandBuffer(cmd);
            }
            finally { CommandBufferPool.Release(cmd); }
        }

        public void Save(string folder)
        {
            var previous = RenderTexture.active;
            var pixels = new Texture2D(frame.width, frame.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = frame;
                pixels.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fffffff}_{Guid.NewGuid():N}.png");
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.Destroy(pixels);
            }
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            source = null;
            if (frame) RenderTexture.ReleaseTemporary(frame);
            frame = null;
        }
    }
}
