using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.XR;

namespace ExoOneVR
{
    // Give each eye a full render of the stock camera stack. This keeps the game's
    // monoscopic screen effects in their original code path with real per-eye views.
    internal sealed class EyeRenderCamera : MonoBehaviour
    {
        private readonly List<Camera> sceneCameras = new List<Camera>(8);
        private readonly RenderTexture[] eyeBuffers = new RenderTexture[2];
        private Camera output;
        private Camera uiCamera;
        private int uiLayerMask;
        private ManualLogSource log;
        private readonly string[] reportedTransfers = new string[2];
        public bool Failed { get; private set; }
        public int RenderingSourceEye { get; private set; }
        public RenderTexture GetEyeBufferForDiagnostics(int eye) { return eyeBuffers[eye]; }

        public void Initialize(ManualLogSource logger)
        {
            log = logger;
            RenderingSourceEye = -1;
            output = gameObject.AddComponent<Camera>();
            output.enabled = false;
            output.cullingMask = 0;
            output.renderingPath = RenderingPath.Forward;
            output.clearFlags = CameraClearFlags.SolidColor;
            output.backgroundColor = Color.black;
            output.allowHDR = false;
            output.allowMSAA = false;
            output.depth = 1000f;
            output.stereoTargetEye = StereoTargetEyeMask.Both;
        }

        public void BeginFrame(XRDisplaySubsystem xrDisplay, Camera view, Camera uiCamera, int uiLayerMask, float worldUnitsPerMeter,
            Camera replacedTitleCamera)
        {
            if (Failed || !view || output.enabled || xrDisplay.GetRenderPassCount() != 2)
                return;
            this.uiCamera = uiCamera;
            this.uiLayerMask = uiLayerMask;
            foreach (var camera in Camera.allCameras)
            {
                if (camera == output || !camera.isActiveAndEnabled || camera.targetTexture || camera.targetDisplay != 0)
                    continue;
                sceneCameras.Add(camera);
            }
            if (sceneCameras.Count == 0)
                return;
            sceneCameras.Sort(CompareDepth);
            output.transform.SetPositionAndRotation(view.transform.position, view.transform.rotation);
            output.nearClipPlane = view.nearClipPlane;
            output.farClipPlane = view.farClipPlane;
            XRDevice.DisableAutoXRCameraTracking(output, true);

            var previous = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            try
            {
                // Camera.Render changes the active graphics state. Finish the game cameras
                // before Unity begins either pass of its OpenXR output camera.
                PrepareEye(xrDisplay, 0, worldUnitsPerMeter, replacedTitleCamera);
                PrepareEye(xrDisplay, 1, worldUnitsPerMeter, replacedTitleCamera);
                foreach (var camera in sceneCameras)
                    if (camera)
                        camera.enabled = false;
                output.enabled = true;
            }
            catch (Exception error)
            {
                log.LogError("An independent eye render failed. " + error);
                Failed = true;
                sceneCameras.Clear();
            }
            finally
            {
                RenderingSourceEye = -1;
                RenderTexture.active = previous;
                GL.sRGBWrite = previousSrgb;
            }
        }

        public void EndFrame()
        {
            if (output)
                output.enabled = false;
            foreach (var camera in sceneCameras)
                if (camera)
                    camera.enabled = true;
            sceneCameras.Clear();
        }

        public void ReleaseEyeBuffers()
        {
            for (int eye = 0; eye < eyeBuffers.Length; eye++)
            {
                reportedTransfers[eye] = null;
                if (eyeBuffers[eye])
                {
                    Destroy(eyeBuffers[eye]);
                    eyeBuffers[eye] = null;
                }
            }
        }

        private void OnDestroy() { ReleaseEyeBuffers(); }

        private static int CompareDepth(Camera left, Camera right) { return left.depth.CompareTo(right.depth); }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (Failed || output.stereoActiveEye == Camera.MonoOrStereoscopicEye.Mono)
            {
                Graphics.Blit(source, destination);
                return;
            }
            int eye = output.stereoActiveEye == Camera.MonoOrStereoscopicEye.Right ? 1 : 0;
            var buffer = eyeBuffers[eye];
            if (!buffer)
            {
                Graphics.Blit(source, destination);
                return;
            }
            // Unity's built-in XR image effect uses the screen presentation convention.
            // Blit applies the target orientation that a byte-for-byte texture copy bypasses.
            bool previousSrgb = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear && (!destination || destination.sRGB);
                Graphics.Blit(buffer, destination);
            }
            finally { GL.sRGBWrite = previousSrgb; }
            LogTransfer(eye, buffer, destination);
        }

        private void LogTransfer(int eye, RenderTexture buffer, RenderTexture destination)
        {
            if (reportedTransfers[eye] != null)
                return;
            reportedTransfers[eye] = "Unity XR image blit, source " + buffer.width + "x" + buffer.height + " " + buffer.graphicsFormat +
                ", destination " + (destination ? destination.width + "x" + destination.height + " " + destination.graphicsFormat : "backbuffer");
            log.LogInfo("Eye transfer " + (eye == 0 ? "left" : "right") + ": " + reportedTransfers[eye]);
        }

        private void PrepareEye(XRDisplaySubsystem display, int eye, float worldUnitsPerMeter, Camera replacedTitleCamera)
        {
            XRDisplaySubsystem.XRRenderPass pass;
            XRDisplaySubsystem.XRRenderParameter parameters;
            display.GetRenderPass(eye, out pass);
            pass.GetRenderParameter(output, 0, out parameters);
            var eyeToWorld = parameters.view.inverse;
            var eyeRotation = Quaternion.LookRotation(-eyeToWorld.GetColumn(2), eyeToWorld.GetColumn(1));
            var inverseOutputRotation = Quaternion.Inverse(output.transform.rotation);
            var eyeOffset = inverseOutputRotation * ((Vector3)eyeToWorld.GetColumn(3) - output.transform.position);
            var relativeEyeRotation = inverseOutputRotation * eyeRotation;

            var buffer = GetEyeBuffer(eye, pass.renderTargetDesc);
            RenderTexture.active = buffer;
            GL.Clear(true, true, Color.black);
            RenderingSourceEye = eye;
            foreach (var camera in sceneCameras)
                if (camera && camera != replacedTitleCamera && camera.isActiveAndEnabled)
                    RenderEye(camera, buffer, parameters.projection, eyeOffset * worldUnitsPerMeter, relativeEyeRotation,
                        camera == uiCamera ? 0 : uiLayerMask);
        }

        private RenderTexture GetEyeBuffer(int eye, RenderTextureDescriptor target)
        {
            var buffer = eyeBuffers[eye];
            if (buffer && buffer.IsCreated() && buffer.width == target.width && buffer.height == target.height && buffer.graphicsFormat == target.graphicsFormat)
                return buffer;
            if (buffer)
                Destroy(buffer);
            reportedTransfers[eye] = null;
            var descriptor = new RenderTextureDescriptor(target.width, target.height, target.graphicsFormat, 24);
            buffer = new RenderTexture(descriptor) { name = "Exo One VR eye " + eye };
            eyeBuffers[eye] = buffer;
            if (!buffer.Create())
                throw new InvalidOperationException("Could not allocate the eye texture at " + target.width + "x" + target.height + ".");
            return buffer;
        }

        private static void RenderEye(Camera camera, RenderTexture buffer, Matrix4x4 projection,
            Vector3 eyeOffset, Quaternion eyeRotation, int excludedLayers)
        {
            var position = camera.transform.localPosition;
            var rotation = camera.transform.localRotation;
            var stereo = camera.stereoTargetEye;
            var target = camera.targetTexture;
            var mask = camera.cullingMask;
            var postProcess = camera.GetComponent<PostProcessLayer>();
            bool useFxaa = postProcess && postProcess.antialiasingMode == PostProcessLayer.Antialiasing.TemporalAntialiasing;
            var near = camera.nearClipPlane;
            var far = camera.farClipPlane;
            projection.m22 = -(far + near) / (far - near);
            projection.m23 = -2f * far * near / (far - near);
            try
            {
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.targetTexture = buffer;
                camera.cullingMask = mask & ~excludedLayers;
                camera.transform.SetPositionAndRotation(camera.transform.position + camera.transform.rotation * eyeOffset,
                    camera.transform.rotation * eyeRotation);
                // The stock mono TAA path resets the projection to the game FOV and shares its history between eyes.
                if (useFxaa)
                    postProcess.antialiasingMode = PostProcessLayer.Antialiasing.FastApproximateAntialiasing;
                camera.projectionMatrix = projection;
                CetoStereo.BeginEye(camera);
                camera.Render();
            }
            finally
            {
                CetoStereo.EndEye();
                camera.transform.localPosition = position;
                camera.transform.localRotation = rotation;
                camera.targetTexture = target;
                camera.cullingMask = mask;
                if (useFxaa)
                    postProcess.antialiasingMode = PostProcessLayer.Antialiasing.TemporalAntialiasing;
                camera.stereoTargetEye = stereo;
                camera.ResetProjectionMatrix();
            }
        }
    }
}
