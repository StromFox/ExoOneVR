using System;
using UnityEngine;

namespace ExoOneVR
{
    internal sealed class TitleVideoUpscaler : IDisposable
    {
        private const int Scale = 4;
        private readonly Material sharpen;
        private RenderTexture output;
        private Texture lastSource;
        private long lastFrame = -1;

        public TitleVideoUpscaler()
        {
            var shader = Shader.Find("Hidden/Mirza Beig/Image Effects/Sharpen");
            if (!shader || !shader.isSupported) return;
            sharpen = new Material(shader);
            sharpen.SetFloat("_strength", .35f);
            sharpen.SetFloat("_edgeMult", .2f);
        }

        public Texture Render(Texture source, long frame)
        {
            if (!sharpen) return source;
            int width = source.width * Scale;
            int height = source.height * Scale;
            if (width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize) return source;
            if (!output || output.width != width || output.height != height)
            {
                if (output) UnityEngine.Object.Destroy(output);
                output = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
                {
                    name = "Exo One VR TitleSphere upscale",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
            }
            if (!output.IsCreated())
            {
                if (!output.Create()) return source;
                lastFrame = -1;
            }
            if (frame != lastFrame || source != lastSource)
            {
                var previous = RenderTexture.active;
                bool previousSrgb = GL.sRGBWrite;
                try
                {
                    GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear && output.sRGB;
                    Graphics.Blit(source, output, sharpen, 0);
                }
                finally
                {
                    RenderTexture.active = previous;
                    GL.sRGBWrite = previousSrgb;
                }
                lastSource = source;
                lastFrame = frame;
            }
            return output;
        }

        public void Dispose()
        {
            if (output) UnityEngine.Object.Destroy(output);
            if (sharpen) UnityEngine.Object.Destroy(sharpen);
        }
    }
}
