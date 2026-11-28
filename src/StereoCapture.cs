using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Video;
using UnityEngine.XR;

namespace ExoOneVR
{
    internal sealed class StereoCapture
    {
        private readonly ManualLogSource log;
        private readonly string root = Path.Combine(Paths.BepInExRootPath, "diagnostics");
        private readonly XInputChord chord = new XInputChord();
        private readonly StringBuilder cameraLog = new StringBuilder();
        private string request;
        private float requestedAt;
        private float nextFileCheck;
        private readonly bool includeSourceImages = Array.IndexOf(Environment.GetCommandLineArgs(), "-exo-vr-capture-sources") >= 0;

        public StereoCapture(ManualLogSource log) { this.log = log; }

        public void Poll()
        {
            if (Input.GetKeyDown(KeyCode.F9) || chord.Pressed(GamepadButtons.LeftStick | GamepadButtons.RightStick))
                Request("manual");
            if (Time.realtimeSinceStartup < nextFileCheck)
                return;
            nextFileCheck = Time.realtimeSinceStartup + 0.25f;
            var trigger = Path.Combine(root, "capture.request");
            if (!File.Exists(trigger))
                return;
            try
            {
                Request(File.ReadAllText(trigger).Trim());
                File.Delete(trigger);
            }
            catch (IOException) { }
        }

        private void Request(string label)
        {
            request = label;
            requestedAt = Time.realtimeSinceStartup;
            cameraLog.Length = 0;
        }

        public void RecordCamera(Camera camera, int sourceEye)
        {
            if (request == null)
                return;
            if (sourceEye >= 0 && camera.targetTexture && camera.targetTexture.name == "Exo One VR eye " + sourceEye)
            {
                cameraLog.AppendLine("Source camera " + camera.name + " for eye " + sourceEye);
                cameraLog.AppendLine("Source view:").AppendLine(camera.worldToCameraMatrix.ToString("F6"));
                cameraLog.AppendLine("Source projection:").AppendLine(camera.projectionMatrix.ToString("F6"));
            }
            if (!camera.stereoEnabled || camera.targetTexture)
                return;
            cameraLog.AppendLine(string.Format("Camera {0} activeEye={1} path={2} clear={3} rect={4} position={5} rotation={6}",
                camera.name, camera.stereoActiveEye, camera.actualRenderingPath, camera.clearFlags, camera.rect,
                camera.transform.position.ToString("F5"), camera.transform.rotation.ToString("F5")));
            foreach (var effect in camera.GetComponents<Behaviour>())
                if (effect && effect != camera && effect.isActiveAndEnabled)
                    cameraLog.AppendLine("Enabled camera component: " + effect.GetType().FullName);
            foreach (Camera.StereoscopicEye eye in new[] { Camera.StereoscopicEye.Left, Camera.StereoscopicEye.Right })
            {
                cameraLog.AppendLine(eye + " camera view:").AppendLine(camera.GetStereoViewMatrix(eye).ToString("F6"));
                cameraLog.AppendLine(eye + " camera projection:").AppendLine(camera.GetStereoProjectionMatrix(eye).ToString("F6"));
            }
        }

        public void Save(OpenXrSession session, StereoCamera camera, EyeRenderCamera renderer)
        {
            if (request == null)
                return;
            if (session.Display.GetRenderPassCount() < 2 || cameraLog.Length == 0)
            {
                cameraLog.Length = 0;
                if (Time.realtimeSinceStartup - requestedAt < 10f)
                    return;
                log.LogWarning("Stereo capture timed out while waiting for a rendered eye pair.");
                request = null;
                return;
            }
            var name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-f" + Time.frameCount;
            var folder = Path.Combine(root, name);
            var report = new StringBuilder();
            report.AppendLine("Capture label: " + request);
            report.AppendLine("Frame: " + Time.frameCount + ", app frame interval ms: " + (Time.unscaledDeltaTime * 1000f).ToString("F2"));
            report.AppendLine("OpenXR state: " + session.Status + ", eye scale: " + XRSettings.eyeTextureResolutionScale);
            report.AppendLine("Tracking camera: " + (camera.View ? camera.View.name : "none"));
            for (int i = 0; i < SceneManager.sceneCount; i++)
                report.AppendLine("Loaded scene: " + SceneManager.GetSceneAt(i).name);
            foreach (var video in UnityEngine.Object.FindObjectsOfType<VideoPlayer>())
                if (video.isActiveAndEnabled)
                    report.AppendLine(string.Format("Video {0}: playing={1}, mode={2}, camera={3}, target={4}, aspect={5}, clip={6}, frame={7}",
                        video.name, video.isPlaying, video.renderMode,
                        video.targetCamera ? video.targetCamera.name : "none",
                        video.targetTexture ? video.targetTexture.name : "none", video.aspectRatio,
                        video.clip ? video.clip.name : "none", video.frame));
            report.AppendLine(camera.PoseDetails());
            var craftCollider = Player.playerSphereCol;
            if (craftCollider && craftCollider.enabled && craftCollider.gameObject.activeInHierarchy && camera.WorldUnitsPerMeter > 0f)
            {
                var size = craftCollider.bounds.size / camera.WorldUnitsPerMeter;
                report.AppendLine("Craft collider bounds (meters): " + size.ToString("F3"));
            }
            camera.LogVideoPanels(report);
            report.Append(cameraLog);
            request = null;
            cameraLog.Length = 0;

            try
            {
                Directory.CreateDirectory(folder);
                var display = session.Display;
                int passCount = display.GetRenderPassCount();
                report.AppendLine("Render pass count: " + passCount);
                var left = FindEye(display, camera.View, 0, report);
                var right = FindEye(display, camera.View, 1, report);
                if (!left.Texture || !right.Texture ||
                    (left.Texture == right.Texture && left.Slice == right.Slice && left.Crop == right.Crop))
                {
                    left = FindMirrorEye(display, XRMirrorViewBlitMode.LeftEye, report);
                    right = FindMirrorEye(display, XRMirrorViewBlitMode.RightEye, report);
                }
                if (!left.Texture || !right.Texture ||
                    (left.Texture == right.Texture && left.Slice == right.Slice && left.Crop == right.Crop))
                    throw new InvalidOperationException("Unity did not expose two distinguishable eye sources for this frame.");

                File.WriteAllBytes(Path.Combine(folder, "left.png"), ReadSubmittedPng(left));
                File.WriteAllBytes(Path.Combine(folder, "right.png"), ReadSubmittedPng(right));
                report.AppendLine("Captured submitted D3D11 eye textures in top-left row order before headset compositor processing.");
                if (includeSourceImages && renderer && !renderer.Failed)
                {
                    for (int eye = 0; eye < 2; eye++)
                    {
                        var source = renderer.GetEyeBufferForDiagnostics(eye);
                        if (source)
                            File.WriteAllBytes(Path.Combine(folder, eye == 0 ? "source-left.png" : "source-right.png"),
                                ReadPng(new EyeSource(source, 0, new Rect(0f, 0f, 1f, 1f))));
                    }
                }
                log.LogInfo("Stereo capture saved to " + folder);
            }
            catch (Exception error)
            {
                report.AppendLine(error.ToString());
                log.LogWarning("Stereo capture failed: " + error.Message);
            }
            if (Directory.Exists(folder))
            {
                try { File.WriteAllText(Path.Combine(folder, "frame.txt"), report.ToString()); }
                catch (IOException error) { log.LogWarning("Could not write capture log: " + error.Message); }
            }
        }

        private static EyeSource FindEye(XRDisplaySubsystem display, Camera camera, int index, StringBuilder report)
        {
            if (!camera || display.GetRenderPassCount() <= index)
                return default(EyeSource);
            XRDisplaySubsystem.XRRenderPass pass;
            XRDisplaySubsystem.XRRenderParameter eye;
            display.GetRenderPass(index, out pass);
            if (pass.GetRenderParameterCount() != 1)
                return default(EyeSource);
            pass.GetRenderParameter(camera, 0, out eye);
            var texture = display.GetRenderTextureForRenderPass(index);
            var target = pass.renderTargetDesc;
            report.AppendLine(string.Format("Pass {0}: texture={1}, viewport={2}, slice={3}, format={4}, size={5}x{6}",
                index, texture ? texture.GetInstanceID().ToString() : "missing", eye.viewport, eye.textureArraySlice,
                target.graphicsFormat, target.width, target.height));
            report.AppendLine("Pass view:").AppendLine(eye.view.ToString("F6"));
            report.AppendLine("Pass projection:").AppendLine(eye.projection.ToString("F6"));
            if (!texture)
                return default(EyeSource);
            return new EyeSource(texture, eye.textureArraySlice, eye.viewport);
        }

        private static EyeSource FindMirrorEye(XRDisplaySubsystem display, int mode, StringBuilder report)
        {
            XRDisplaySubsystem.XRMirrorViewBlitDesc mirror;
            if (!display.GetMirrorViewBlitDesc(null, out mirror, mode) || mirror.blitParamsCount != 1)
                return default(EyeSource);
            XRDisplaySubsystem.XRBlitParams entry;
            mirror.GetBlitParameter(0, out entry);
            report.AppendLine(string.Format("Mirror mode {0}: texture={1}, slice={2}, rect={3}",
                mode, entry.srcTex ? entry.srcTex.GetInstanceID().ToString() : "missing", entry.srcTexArraySlice, entry.srcRect));
            return new EyeSource(entry.srcTex, entry.srcTexArraySlice, entry.srcRect);
        }

        private static byte[] ReadSubmittedPng(EyeSource source)
        {
            var texture = source.Texture;
            int x = Mathf.RoundToInt(texture.width * source.Crop.x);
            int y = Mathf.RoundToInt(texture.height * source.Crop.y);
            int width = Mathf.RoundToInt(texture.width * source.Crop.width);
            int height = Mathf.RoundToInt(texture.height * source.Crop.height);
            int slice = texture.dimension == TextureDimension.Tex2DArray ? source.Slice : 0;
            var readback = AsyncGPUReadback.Request(texture, 0, x, width, y, height, slice, 1, GraphicsFormat.R8G8B8A8_SRGB);
            readback.WaitForCompletion();
            if (readback.hasError)
                throw new InvalidOperationException("Could not read the submitted D3D11 eye texture.");

            // D3D11 supplies top-first rows. Unity's Texture2D PNG encoder expects bottom-first rows.
            int stride = width * 4;
            var nativeRows = readback.GetData<byte>().ToArray();
            var unityRows = new byte[nativeRows.Length];
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(nativeRows, row * stride, unityRows, (height - row - 1) * stride, stride);

            var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                pixels.LoadRawTextureData(unityRows);
                return pixels.EncodeToPNG();
            }
            finally { UnityEngine.Object.Destroy(pixels); }
        }

        private static byte[] ReadPng(EyeSource source)
        {
            int width = Mathf.Max(1, Mathf.RoundToInt(source.Texture.width * source.Crop.width));
            int height = Mathf.Max(1, Mathf.RoundToInt(source.Texture.height * source.Crop.height));
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            bool oldSrgb = GL.sRGBWrite;
            Texture2D pixels = null;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (source.Texture.dimension == TextureDimension.Tex2DArray)
                    Graphics.Blit(source.Texture, target, source.Crop.size, source.Crop.position, source.Slice, 0);
                else
                    Graphics.Blit(source.Texture, target, source.Crop.size, source.Crop.position);
                RenderTexture.active = target;
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                return pixels.EncodeToPNG();
            }
            finally
            {
                if (pixels) UnityEngine.Object.Destroy(pixels);
                RenderTexture.active = previous;
                GL.sRGBWrite = oldSrgb;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private struct EyeSource
        {
            public readonly RenderTexture Texture;
            public readonly int Slice;
            public readonly Rect Crop;

            public EyeSource(RenderTexture texture, int slice, Rect crop)
            {
                Texture = texture;
                Slice = slice;
                Crop = crop;
            }
        }
    }
}
