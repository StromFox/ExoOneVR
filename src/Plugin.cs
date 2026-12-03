using System;
using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace ExoOneVR
{
    [BepInPlugin("dev.exoone.vr", "Exo One VR", "0.3.0")]
    [BepInProcess("EXO ONE.exe")]
    [DefaultExecutionOrder(-30000)]
    internal sealed class Plugin : BaseUnityPlugin
    {
        private ConfigEntry<bool> diagnostics;
        private ConfigEntry<float> resolution;
        private ConfigEntry<bool> overrideResolution;
        private ConfigEntry<bool> autoReconnect;
        private ConfigEntry<bool> renderEyesIndependently;
        private ConfigEntry<bool> motionControllers;
        private OpenXrSession xr;
        private MotionGamepad motionGamepad;
        private StereoCamera stereo;
        private StereoCapture capture;
        private EyeRenderCamera eyeRenderer;
        private Harmony harmony;
        private float oldResolution;
        private float nextDiagnostic;
        private float readyDeadline;
        private float nextSessionAttempt;
        private float retryDelay = 2f;
        private bool appliedResolution;
        private bool servicesReady;
        private bool oldRunInBackground;
        private bool changedBackgroundMode;
        private float nextStereoSample;
        private bool wasRunning;
        private readonly float[] frameIntervals = new float[360];
        private int frameCount;
        private int frameIndex;
        private OpenXrSession.SessionEvent lastStatus;
        private bool cameraFailed;
        private bool enabledCreditsGarbageCollection;

        private void Awake()
        {
            var enabled = Config.Bind("OpenXR", "Enabled", true, "Start OpenXR when the game launches.");
            overrideResolution = Config.Bind("OpenXR", "OverrideResolution", false,
                "Apply a game-side resolution multiplier. The default uses the OpenXR runtime's recommended eye dimensions.");
            resolution = Config.Bind("OpenXR", "ResolutionScale", 1f,
                new ConfigDescription("Optional multiplier for the runtime's eye texture dimensions. Only applies with OverrideResolution enabled.",
                    new AcceptableValueRange<float>(0.50f, 1.50f)));
            autoReconnect = Config.Bind("OpenXR", "AutoReconnect", true, "Restore VR when the headset reconnects without restarting Exo One.");
            renderEyesIndependently = Config.Bind("OpenXR", "RenderEyesIndependently", true,
                "Render the stock camera stack into separate eye targets before OpenXR submission.");
            motionControllers = Config.Bind("Controls", "MotionControllers", true,
                "Use supported OpenXR motion controllers as a gamepad when a regular gamepad is disconnected.");
            diagnostics = Config.Bind("Diagnostics", "Verbose", false, "Log cameras, canvases and XR frame statistics.");
            var particleCompatibility = Config.Bind("OpenXR", "Sagan4AmdParticleWorkaround", true,
                "On the affected AMD D3D11 driver, suppress legacy particle effects in Sagan4 to prevent unbounded native memory growth.");
            var transitionTrailCompatibility = Config.Bind("OpenXR", "AmdTransitionParticleWorkaround", true,
                "On the affected AMD D3D11 driver, suppress legacy particles in the Sagan4 wormhole and IceWorld while preserving the whiteout clock.");
            var levelParticleCompatibility = Config.Bind("OpenXR", "AmdLevelParticleWorkaround", true,
                "On the affected AMD D3D11 driver, hide legacy particle draws in affected levels while preserving particle simulation.");
            if (!enabled.Value || Array.IndexOf(Environment.GetCommandLineArgs(), "-exo-vr-off") >= 0)
            {
                Logger.LogInfo("OpenXR is disabled. Using the stock camera and UI.");
                return;
            }
            if (Application.unityVersion != "2021.1.27f1" || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                Logger.LogWarning("OpenXR requires the inspected Unity 2021.1.27f1 D3D11 player.");
                return;
            }
            Logger.LogInfo("Graphics: " + SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType +
                " / " + (GraphicsSettings.currentRenderPipeline == null ? "built-in pipeline" : GraphicsSettings.currentRenderPipeline.name));
            if ((particleCompatibility.Value || transitionTrailCompatibility.Value || levelParticleCompatibility.Value) &&
                ParticleCompatibility.IsAffectedDriver())
            {
                var workaround = gameObject.AddComponent<ParticleCompatibility>();
                workaround.ForSagan = particleCompatibility.Value;
                workaround.ForTransitions = transitionTrailCompatibility.Value;
                workaround.ForLevels = levelParticleCompatibility.Value;
                if (particleCompatibility.Value)
                    Logger.LogInfo("Sagan4 particle compatibility enabled for AMD D3D11 driver " + ParticleCompatibility.AffectedDriverVersion + ".");
                if (transitionTrailCompatibility.Value)
                    Logger.LogInfo("Wormhole and IceWorld particle compatibility enabled for AMD D3D11 driver " + ParticleCompatibility.AffectedDriverVersion + ".");
                if (levelParticleCompatibility.Value)
                    Logger.LogInfo("Level particle rendering compatibility enabled for AMD D3D11 driver " + ParticleCompatibility.AffectedDriverVersion + ".");
            }
            stereo = new StereoCamera(Config, Logger, diagnostics);
            capture = new StereoCapture(Logger);
            if (motionControllers.Value)
            {
                try { motionGamepad = new MotionGamepad(Logger); }
                catch (Exception error) { Logger.LogWarning("Motion controller input is unavailable. " + error.Message); }
            }
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (servicesReady)
                return;
            try
            {
                harmony = new Harmony("dev.exoone.vr.comfort");
                StereoCamera.InstallCameraPatches(harmony);
                oldRunInBackground = Application.runInBackground;
                Application.runInBackground = true;
                changedBackgroundMode = true;
                Application.onBeforeRender += ApplyStereo;
                Camera.onPreRender += SampleStereo;
                if (renderEyesIndependently.Value)
                {
                    var eyeObject = new GameObject("Exo One VR eye output");
                    DontDestroyOnLoad(eyeObject);
                    eyeRenderer = eyeObject.AddComponent<EyeRenderCamera>();
                    eyeRenderer.Initialize(Logger);
                }
                servicesReady = true;
                StartCoroutine(RestoreAfterRendering());
                StartVr();
            }
            catch (Exception error)
            {
                Logger.LogError("Could not initialize the VR mod. Continuing in flatscreen mode. " + error);
                RemoveServices();
            }
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void StartVr()
        {
            xr = new OpenXrSession(Logger);
            try
            {
                xr.Start(motionControllers.Value);
                readyDeadline = Time.realtimeSinceStartup + 20f;
            }
            catch (Exception error)
            {
                Logger.LogWarning("OpenXR session could not start. Using flatscreen mode. " + error.Message);
                StopVr();
            }
        }

        private void FixedUpdate()
        {
            if (eyeRenderer)
                eyeRenderer.EndFrame();
            if (stereo != null)
                stereo.RestoreFrame();
        }

        private void Update()
        {
            if (!servicesReady)
                return;
            if (eyeRenderer)
                eyeRenderer.EndFrame();
            stereo.RestoreFrame();
            float now = Time.realtimeSinceStartup;
            if (xr != null && (cameraFailed || xr.Terminal || (!xr.Running && !wasRunning && now >= readyDeadline)))
            {
                Logger.LogWarning("OpenXR session stopped or did not become ready. Continuing in flatscreen mode.");
                StopVr();
            }
            if (xr == null && autoReconnect.Value && !cameraFailed && now >= nextSessionAttempt)
            {
                Logger.LogInfo("Waiting for the OpenXR headset. Trying to start a session.");
                StartVr();
            }
            bool running = xr != null && xr.Running;
            if (running && !wasRunning)
            {
                retryDelay = 2f;
                nextStereoSample = 0f;
                if (overrideResolution.Value)
                {
                    oldResolution = XRSettings.eyeTextureResolutionScale;
                    XRSettings.eyeTextureResolutionScale = resolution.Value;
                    appliedResolution = true;
                }
                Logger.LogInfo(appliedResolution
                    ? "VR active. Game-side resolution override is " + XRSettings.eyeTextureResolutionScale + "."
                    : "VR active. The OpenXR runtime controls eye resolution.");
            }
            if (wasRunning && !running)
            {
                stereo.Restore();
                readyDeadline = now + 12f;
                RestoreResolution();
                Logger.LogInfo("OpenXR display stopped. Waiting for the headset to reconnect.");
            }
            wasRunning = running;
            UpdateCreditsGarbageCollection(running);
            if (motionGamepad != null)
                motionGamepad.Update(running && xr.ControllersReady && xr.Status == OpenXrSession.SessionEvent.Focused);
            stereo.UpdateInput(running);
            if (running)
                capture.Poll();
            var status = xr != null ? xr.Status : OpenXrSession.SessionEvent.Idle;
            if (status != lastStatus && xr != null && diagnostics.Value)
                Logger.LogInfo("OpenXR session state: " + status);
            lastStatus = status;
            if (diagnostics.Value && running && status == OpenXrSession.SessionEvent.Focused)
            {
                frameIntervals[frameIndex] = Time.unscaledDeltaTime * 1000f;
                frameIndex = (frameIndex + 1) % frameIntervals.Length;
                frameCount = Math.Min(frameCount + 1, frameIntervals.Length);
            }
            else
            {
                frameIndex = 0;
                frameCount = 0;
            }
            if (diagnostics.Value && now >= nextDiagnostic)
            {
                nextDiagnostic = now + 10f;
                LogScene();
            }
        }

        [BeforeRenderOrder(100)]
        private void ApplyStereo()
        {
            if (xr == null || !xr.Running || cameraFailed)
                return;
            try
            {
                bool independentEyes = eyeRenderer && !eyeRenderer.Failed && xr.Display.GetRenderPassCount() == 2;
                stereo.Apply(independentEyes);
                if (independentEyes)
                    eyeRenderer.BeginFrame(xr.Display, stereo.View, stereo.UiCamera, stereo.UiLayerMask, stereo.WorldUnitsPerMeter,
                        stereo.ReplacedTitleCamera);
            }
            catch (Exception error)
            {
                Logger.LogError("Could not prepare stereo cameras. Continuing in flatscreen mode. " + error);
                cameraFailed = true;
                stereo.RestoreFrame();
            }
        }

        private IEnumerator RestoreAfterRendering()
        {
            var end = new WaitForEndOfFrame();
            while (servicesReady)
            {
                yield return end;
                if (xr != null && xr.Running)
                    capture.Save(xr, stereo, eyeRenderer);
                if (eyeRenderer)
                    eyeRenderer.EndFrame();
                stereo.RestoreFrame();
            }
        }

        private void SampleStereo(Camera camera)
        {
            capture.RecordCamera(camera, eyeRenderer ? eyeRenderer.RenderingSourceEye : -1);
            if (xr == null || !xr.Running || !camera.stereoEnabled || camera.targetTexture ||
                Time.realtimeSinceStartup < nextStereoSample || (nextStereoSample > 0f && !diagnostics.Value))
                return;
            var display = xr.Display;
            int passCount = display.GetRenderPassCount();
            if (passCount != 2)
                return;
            XRDisplaySubsystem.XRRenderPass left, right;
            XRDisplaySubsystem.XRRenderParameter leftEye, rightEye;
            display.GetRenderPass(0, out left);
            display.GetRenderPass(1, out right);
            left.GetRenderParameter(camera, 0, out leftEye);
            right.GetRenderParameter(camera, 0, out rightEye);
            Vector4 leftPosition = leftEye.view.inverse.GetColumn(3);
            Vector4 rightPosition = rightEye.view.inverse.GetColumn(3);
            float eyeSeparation = Vector4.Distance(leftPosition, rightPosition);
            if (eyeSeparation < 0.001f)
                return;
            nextStereoSample = Time.realtimeSinceStartup + 10f;
            float refresh, gpuSeconds;
            Logger.LogInfo(string.Format("Stereo {0}: {1} passes, {2:0.0} mm eye separation, {3}x{4} per eye, " +
                "horizontal projection offsets {5:0.000}/{6:0.000}, refresh {7}, GPU {8}.",
                camera.name, passCount, eyeSeparation * 1000f, left.renderTargetDesc.width, left.renderTargetDesc.height,
                leftEye.projection.m02, rightEye.projection.m02,
                display.TryGetDisplayRefreshRate(out refresh) ? refresh.ToString("0.0") + " Hz" : "unavailable",
                display.TryGetAppGPUTimeLastFrame(out gpuSeconds) ? (gpuSeconds * 1000f).ToString("0.00") + " ms" : "unavailable"));
        }

        private void LogScene()
        {
            Logger.LogInfo("Scene " + SceneManager.GetActiveScene().name + ", OpenXR running=" + (xr != null && xr.Running));
            if (frameCount > 0)
            {
                var sorted = new float[frameCount];
                Array.Copy(frameIntervals, sorted, frameCount);
                Array.Sort(sorted);
                Logger.LogInfo(string.Format("App frame intervals ({0} frames): median {1:0.00} ms, p95 {2:0.00} ms.",
                    frameCount, sorted[frameCount / 2], sorted[(int)Math.Ceiling(frameCount * 0.95) - 1]));
            }
            foreach (var camera in Camera.allCameras)
                Logger.LogInfo("Camera " + camera.name + " tag=" + camera.tag + " target=" + camera.targetTexture +
                    " stereo=" + camera.stereoEnabled + " eye=" + camera.stereoTargetEye + " path=" + camera.actualRenderingPath);
            foreach (var canvas in FindObjectsOfType<Canvas>())
                if (canvas.isRootCanvas)
                    Logger.LogInfo("Canvas " + canvas.name + " mode=" + canvas.renderMode + " camera=" + canvas.worldCamera);
        }

        private void StopVr()
        {
            if (eyeRenderer)
            {
                eyeRenderer.EndFrame();
                eyeRenderer.ReleaseEyeBuffers();
            }
            stereo.Restore();
            RestoreResolution();
            if (xr != null)
            {
                try { xr.Dispose(); }
                catch (Exception error) { Logger.LogError("OpenXR shutdown: " + error); }
                xr = null;
            }
            wasRunning = false;
            nextSessionAttempt = Time.realtimeSinceStartup + retryDelay;
            retryDelay = Math.Min(retryDelay * 2f, 12f);
        }

        private void RestoreResolution()
        {
            if (!appliedResolution)
                return;
            XRSettings.eyeTextureResolutionScale = oldResolution;
            appliedResolution = false;
        }

        private void UpdateCreditsGarbageCollection(bool vrRunning)
        {
            var game = GameManager.instance;
            bool creditsFlight = vrRunning && GameOver.instance && game &&
                game.currentSceneName == "Jupiter" && game.levelState == GameManager.LevelState.Gameplay;
            if (!creditsFlight)
            {
                RestoreCreditsGarbageCollection();
                return;
            }
            if (GarbageCollector.isIncremental && GarbageCollector.GCMode == GarbageCollector.Mode.Disabled)
            {
                GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
                enabledCreditsGarbageCollection = true;
                Logger.LogInfo("Enabled incremental garbage collection for the Jupiter credits flight.");
            }
        }

        private void RestoreCreditsGarbageCollection()
        {
            if (!enabledCreditsGarbageCollection) return;
            if (GarbageCollector.GCMode == GarbageCollector.Mode.Enabled)
                GarbageCollector.GCMode = GarbageCollector.Mode.Disabled;
            enabledCreditsGarbageCollection = false;
        }

        private void RemoveServices()
        {
            servicesReady = false;
            RestoreCreditsGarbageCollection();
            if (motionGamepad != null)
            {
                motionGamepad.Dispose();
                motionGamepad = null;
            }
            Application.onBeforeRender -= ApplyStereo;
            Camera.onPreRender -= SampleStereo;
            if (eyeRenderer)
            {
                eyeRenderer.EndFrame();
                Destroy(eyeRenderer.gameObject);
                eyeRenderer = null;
            }
            if (xr != null)
                StopVr();
            if (harmony != null)
            {
                harmony.UnpatchSelf();
                harmony = null;
            }
            if (changedBackgroundMode)
            {
                Application.runInBackground = oldRunInBackground;
                changedBackgroundMode = false;
            }
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            RemoveServices();
        }
    }
}
