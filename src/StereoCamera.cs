using System.Collections.Generic;
using System.Reflection.Emit;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.XR;

namespace ExoOneVR
{
    internal sealed class StereoCamera
    {
        private static bool suppressShake;
        private static bool xrRunning;
        private readonly ManualLogSource log;
        private readonly StereoUi ui;
        private readonly StereoVideo video;
        private readonly XInputChord chord = new XInputChord();
        private readonly ConfigEntry<GamepadButtons> recenterButtons;
        private readonly ConfigEntry<float> recenterWindow;
        private readonly ConfigEntry<KeyCode> recenterKey;
        private readonly ConfigEntry<bool> stabilizeHeading;
        private readonly ConfigEntry<bool> reduceRoll;
        private readonly ConfigEntry<bool> reduceShake;
        private readonly ConfigEntry<float> worldUnitsPerMeter;
        private readonly ConfigEntry<float> seatedHeight;
        private readonly ConfigEntry<float> uiDistance;
        private readonly ConfigEntry<float> uiWidth;
        private readonly ConfigEntry<float> canvasVerticalOffset;
        private readonly ConfigEntry<float> videoVerticalOffset;
        private readonly ConfigEntry<bool> floatUi;
        private readonly ConfigEntry<bool> verbose;
        private readonly List<CameraState> moved = new List<CameraState>(6);
        private Camera previousView;
        private Quaternion heading;
        private Quaternion zeroYaw = Quaternion.identity;
        private Vector3 zeroPosition;
        private Vector3 headPosition;
        private Quaternion headRotation = Quaternion.identity;
        private bool hasPose;
        private bool recenter = true;
        private int renderedFrame = -1;
        private Vector3 stockPosition;
        private Quaternion stockRotation;
        private Quaternion anchorRotation;
        private Vector3 anchorPosition;

        public Camera View { get { return previousView; } }
        public Camera UiCamera { get; private set; }
        public int UiLayerMask { get { return floatUi.Value ? 1 << ui.Layer : 0; } }
        public Camera ReplacedTitleCamera { get { return video.ShowingTitleBackdrop && View != UiCamera ? View : null; } }
        public float WorldUnitsPerMeter { get; private set; }

        public void LogVideoPanels(StringBuilder report) { video.LogPanels(report); }

        public string PoseDetails()
        {
            return string.Format("Head pose valid: {0}\nHead tracking position: {1}\nHead tracking rotation: {2}\n" +
                "Seated origin position: {3}\nSeated yaw offset: {4}\nStock camera position: {5}\nStock camera rotation: {6}\n" +
                "Render anchor position: {7}\nRender anchor rotation: {8}\nGameplay heading stabilized: {9}\n" +
                "World units per meter: {10:F3}\nRendered head translation (world units): {11}",
                hasPose, headPosition.ToString("F5"), headRotation.ToString("F5"), zeroPosition.ToString("F5"), zeroYaw.ToString("F5"),
                stockPosition.ToString("F5"), stockRotation.ToString("F5"), anchorPosition.ToString("F5"),
                anchorRotation.ToString("F5"), stabilizeHeading.Value, WorldUnitsPerMeter,
                (previousView ? previousView.transform.position - anchorPosition : Vector3.zero).ToString("F5"));
        }

        public StereoCamera(ConfigFile config, ManualLogSource log, ConfigEntry<bool> verbose)
        {
            this.log = log;
            this.verbose = verbose;
            ui = new StereoUi(log, config.Bind("UI", "HideHudCrosses", true, "Hide the stock crosshair calibration graphic in VR."));
            video = new StereoVideo(log, ui.Layer,
                config.Bind("UI", "ShowStromFoxIntro", true, "Show the StromFox title card when the VR menu first appears."));
            recenterButtons = config.Bind("Controls", "RecenterButton", GamepadButtons.RightStick,
                "Double-click this XInput button to recenter. Set None to disable the gamepad shortcut.");
            recenterWindow = BindFloat(config, "Controls", "RecenterWindowSeconds", 0.45f, 0.2f, 0.75f,
                "Maximum time between the two presses of the recenter button.");
            recenterKey = config.Bind("Controls", "RecenterKey", KeyCode.F8, "Keyboard recenter shortcut.");
            stabilizeHeading = config.Bind("Comfort", "StabilizeGameplayHeading", false,
                "Keep a fixed world heading. The default follows the third-person camera's yaw and keeps roll and pitch level.");
            reduceRoll = config.Bind("Comfort", "ReduceRoll", true, "Level the game camera's roll in VR.");
            reduceShake = config.Bind("Comfort", "SuppressCinemachineNoise", true, "Disable the gameplay camera's Cinemachine noise while VR is active.");
            worldUnitsPerMeter = BindFloat(config, "Comfort", "WorldUnitsPerMeter", 1f, 0.25f, 4f,
                "Number of game world units in one physical meter. Increase to make the world and spacecraft appear smaller.");
            seatedHeight = BindFloat(config, "Comfort", "SeatedHeightMeters", 0f, -1f, 1f,
                "Height offset added to the original camera position after recentering.");
            floatUi = config.Bind("UI", "FloatingCanvases", true, "Place the game's screen-space menus, HUD and prompts in stereo.");
            uiDistance = BindFloat(config, "UI", "DistanceMeters", 2.8f, 1.5f, 6f, "Distance to the floating UI.");
            uiWidth = BindFloat(config, "UI", "WidthMeters", 2.4f, 1f, 4f, "Width of the floating UI.");
            canvasVerticalOffset = BindFloat(config, "UI", "CanvasVerticalOffsetDegrees", 0f, -25f, 25f,
                "Raise the menus, HUD and title backdrop with a positive angle, or lower them with a negative angle.");
            videoVerticalOffset = BindFloat(config, "UI", "VideoVerticalOffsetDegrees", 0f, -25f, 25f,
                "Raise the prerecorded cinematic screen with a positive angle, or lower it with a negative angle.");
        }

        private static ConfigEntry<float> BindFloat(ConfigFile config, string section, string name,
            float value, float min, float max, string description)
        {
            return config.Bind(section, name, value, new ConfigDescription(description, new AcceptableValueRange<float>(min, max)));
        }

        public static void InstallCameraPatches(Harmony harmony)
        {
            var original = AccessTools.Method(typeof(Cinemachine.CinemachineBasicMultiChannelPerlin), "MutateCameraState");
            var prefix = AccessTools.Method(typeof(StereoCamera), "AllowCameraNoise");
            harmony.Patch(original, prefix: new HarmonyMethod(prefix));
            var transpiler = new HarmonyMethod(AccessTools.Method(typeof(StereoCamera), "ReplaceFieldOfViewSetter"));
            harmony.Patch(AccessTools.Method(typeof(Cinemachine.CinemachineBrain), "PushStateToUnityCamera"), transpiler: transpiler);
            harmony.Patch(AccessTools.Method(typeof(Cameras), "SetFieldOfViewLevel"), transpiler: transpiler);
            harmony.Patch(AccessTools.Method(typeof(simul.TrueSkyCamera), "GetRenderStyle"),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(StereoCamera), "ChooseTrueSkyEye")));
            CetoStereo.InstallPatches(harmony);
        }

        private static bool AllowCameraNoise()
        {
            return !suppressShake || !Cameras.instance || !Cameras.instance.gameplayCameraIsActive;
        }

        private static IEnumerable<CodeInstruction> ReplaceFieldOfViewSetter(IEnumerable<CodeInstruction> instructions)
        {
            var setter = AccessTools.PropertySetter(typeof(Camera), "fieldOfView");
            var guardedSetter = AccessTools.Method(typeof(StereoCamera), "SetFieldOfView");
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(setter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = guardedSetter;
                }
                yield return instruction;
            }
        }

        private static void SetFieldOfView(Camera camera, float value)
        {
            if (!xrRunning || !camera || camera.targetTexture || camera.targetDisplay != 0 || camera.stereoTargetEye == StereoTargetEyeMask.None)
                camera.fieldOfView = value;
        }

        private static void ChooseTrueSkyEye(simul.TrueSkyCamera __instance, ref simul.RenderStyle __result)
        {
            if (!xrRunning || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.MultiPass)
                return;
            var camera = __instance.GetComponent<Camera>();
            if (!camera || !camera.stereoEnabled || camera.stereoActiveEye == Camera.MonoOrStereoscopicEye.Mono)
                return;
            // Multipass calls the same camera for each eye, with stereoTargetEye set to Both.
            __result &= ~(simul.RenderStyle.VR_STYLE_SIDE_BY_SIDE | simul.RenderStyle.VR_STYLE_ALTERNATE_EYE);
            if (camera.stereoActiveEye == Camera.MonoOrStereoscopicEye.Right)
                __result |= simul.RenderStyle.VR_STYLE_ALTERNATE_EYE;
        }

        public void UpdateInput(bool running)
        {
            xrRunning = running;
            suppressShake = running && reduceShake.Value;
            if (!running)
                return;
            var button = recenterButtons.Value;
            var captureModifier = button == GamepadButtons.RightStick ? GamepadButtons.LeftStick : GamepadButtons.None;
            bool gamepadRecenter = chord.DoublePressed(button, Time.realtimeSinceStartup, recenterWindow.Value, captureModifier);
            if (Input.GetKeyDown(recenterKey.Value) || gamepadRecenter)
                recenter = true;
        }

        public void Apply(bool independentEyes)
        {
            if (renderedFrame == Time.frameCount)
                return;
            renderedFrame = Time.frameCount;
            xrRunning = true;
            var cameras = Cameras.instance;
            var uiCamera = UIManager.instance ? UIManager.instance.UICamera : null;
            UiCamera = uiCamera;
            var view = cameras ? SelectView(cameras) : Camera.main;
            if (!Usable(view))
                view = SelectFallback(uiCamera);
            if (!view)
                return;

            var device = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            Vector3 position;
            Quaternion rotation;
            bool tracked;
            if ((!device.TryGetFeatureValue(CommonUsages.isTracked, out tracked) || tracked) &&
                device.TryGetFeatureValue(CommonUsages.devicePosition, out position) &&
                device.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation))
            {
                headPosition = position;
                headRotation = rotation;
                hasPose = true;
            }

            var gameRotation = view.transform.rotation;
            if (previousView != view || recenter)
            {
                heading = Yaw(gameRotation, Quaternion.identity);
                video.ReanchorTitle();
            }
            if (previousView != view && verbose.Value)
                log.LogInfo("Tracking camera: " + view.name);
            previousView = view;
            if (recenter && hasPose)
            {
                zeroPosition = headPosition;
                zeroYaw = Quaternion.Inverse(Yaw(headRotation, Quaternion.identity));
                recenter = false;
                log.LogInfo("Headset tracking origin centered.");
            }

            bool gameplay = cameras && view == cameras.mainCamera && cameras.gameplayCameraIsActive;
            Quaternion baseRotation;
            if (gameplay)
                baseRotation = stabilizeHeading.Value ? heading : Yaw(gameRotation, heading);
            else
                baseRotation = reduceRoll.Value ? LevelRoll(gameRotation) : gameRotation;
            float scale = independentEyes ? worldUnitsPerMeter.Value : 1f;
            WorldUnitsPerMeter = scale;
            var origin = view.transform.position + Vector3.up * (seatedHeight.Value * scale);
            stockPosition = view.transform.position;
            stockRotation = gameRotation;
            anchorPosition = origin;
            anchorRotation = baseRotation;
            var headOffset = (zeroYaw * (headPosition - zeroPosition)) * scale;
            var headsetRotation = zeroYaw * headRotation;

            // Snapshot all transforms first. The overlay camera may be a child of the world camera.
            Capture(view);
            if (cameras)
                Capture(cameras.fxOverlayCamera);
            if (floatUi.Value)
                Capture(uiCamera);
            foreach (var camera in Camera.allCameras)
                if (!camera.orthographic && (camera.name == "PlanetOrbitCam" ||
                    (camera.name == "Camera" && cameras && camera.gameObject.scene.name.StartsWith("Wormhole"))))
                    Capture(camera, true);

            if (floatUi.Value && Usable(uiCamera))
            {
                var canvasRotation = baseRotation * Quaternion.Euler(-canvasVerticalOffset.Value, 0f, 0f);
                var videoRotation = baseRotation * Quaternion.Euler(-videoVerticalOffset.Value, 0f, 0f);
                ui.Update(uiCamera, origin, canvasRotation, uiDistance.Value * scale, uiWidth.Value * scale, verbose.Value);
                video.Update(uiCamera, origin, baseRotation, canvasRotation, videoRotation, uiDistance.Value, uiWidth.Value, scale);
                ui.SetHiddenForIntro(video.HidesStockCanvases);
            }
            else
            {
                ui.Restore();
                video.Restore();
            }
            foreach (var state in moved)
            {
                var camera = state.Camera;
                XRDevice.DisableAutoXRCameraTracking(camera, true);
                camera.stereoTargetEye = StereoTargetEyeMask.Both;
                var cameraOrigin = state.UseOwnPose ? state.StockPosition : origin;
                var cameraBaseRotation = state.UseOwnPose ? state.StockRotation : baseRotation;
                camera.transform.SetPositionAndRotation(cameraOrigin + cameraBaseRotation * headOffset, cameraBaseRotation * headsetRotation);
                if (camera == uiCamera && floatUi.Value)
                {
                    camera.orthographic = false;
                    camera.rect = new Rect(0f, 0f, 1f, 1f);
                    camera.cullingMask |= UiLayerMask;
                    // A stock flashback camera can clear the frame after the regular UI camera.
                    if (video.CinematicCameraDepth >= camera.depth)
                        camera.depth = video.CinematicCameraDepth + 1f;
                    if (camera != view && (camera.clearFlags == CameraClearFlags.SolidColor || camera.clearFlags == CameraClearFlags.Skybox))
                        camera.clearFlags = CameraClearFlags.Depth;
                }
                else
                    camera.cullingMask &= ~UiLayerMask;
            }
        }

        private static Camera SelectFallback(Camera uiCamera)
        {
            Camera view = null;
            foreach (var camera in Camera.allCameras)
                if (camera != uiCamera && Usable(camera) && (view == null || camera.depth < view.depth))
                    view = camera;
            return view ? view : (Usable(uiCamera) ? uiCamera : null);
        }

        private static Camera SelectView(Cameras cameras)
        {
            if (cameras.gameplayCameraIsActive && Usable(cameras.mainCamera)) return cameras.mainCamera;
            if (Usable(cameras.cinematicCamera)) return cameras.cinematicCamera;
            if (Usable(cameras.introCamera)) return cameras.introCamera;
            return Usable(cameras.mainCamera) ? cameras.mainCamera : Camera.main;
        }

        private static bool Usable(Camera camera)
        {
            return camera && camera.isActiveAndEnabled && !camera.targetTexture && camera.targetDisplay == 0;
        }

        private void Capture(Camera camera, bool useOwnPose = false)
        {
            if (Usable(camera) && !moved.Exists(x => x.Camera == camera))
                moved.Add(new CameraState(camera, useOwnPose));
        }

        public void RestoreFrame()
        {
            video.RestoreFrame();
            foreach (var state in moved)
                if (state.Camera)
                    state.Restore();
            moved.Clear();
        }

        public void Restore()
        {
            RestoreFrame();
            ui.Restore();
            video.Restore();
            suppressShake = false;
            xrRunning = false;
            hasPose = false;
            recenter = true;
            zeroYaw = Quaternion.identity;
            zeroPosition = Vector3.zero;
            headPosition = Vector3.zero;
            headRotation = Quaternion.identity;
            previousView = null;
        }

        private static Quaternion Yaw(Quaternion rotation, Quaternion fallback)
        {
            var forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
            return forward.sqrMagnitude > 0.00001f ? Quaternion.LookRotation(forward, Vector3.up) : fallback;
        }

        private static Quaternion LevelRoll(Quaternion rotation)
        {
            var forward = rotation * Vector3.forward;
            return Mathf.Abs(Vector3.Dot(forward, Vector3.up)) < 0.999f ? Quaternion.LookRotation(forward, Vector3.up) : rotation;
        }

        private struct CameraState
        {
            public readonly Camera Camera;
            public readonly bool UseOwnPose;
            public readonly Vector3 StockPosition;
            public readonly Quaternion StockRotation;
            private readonly Vector3 localPosition;
            private readonly Quaternion localRotation;
            private readonly Rect viewport;
            private readonly int mask;
            private readonly bool orthographic;
            private readonly StereoTargetEyeMask eye;
            private readonly CameraClearFlags clearFlags;
            private readonly float depth;

            public CameraState(Camera camera, bool useOwnPose)
            {
                Camera = camera;
                UseOwnPose = useOwnPose;
                StockPosition = camera.transform.position;
                StockRotation = camera.transform.rotation;
                localPosition = camera.transform.localPosition;
                localRotation = camera.transform.localRotation;
                viewport = camera.rect;
                mask = camera.cullingMask;
                orthographic = camera.orthographic;
                eye = camera.stereoTargetEye;
                clearFlags = camera.clearFlags;
                depth = camera.depth;
            }

            public void Restore()
            {
                Camera.transform.localPosition = localPosition;
                Camera.transform.localRotation = localRotation;
                Camera.rect = viewport;
                Camera.cullingMask = mask;
                Camera.orthographic = orthographic;
                Camera.stereoTargetEye = eye;
                Camera.clearFlags = clearFlags;
                Camera.depth = depth;
                XRDevice.DisableAutoXRCameraTracking(Camera, false);
            }
        }
    }
}
