using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using Rewired;
using UnityEngine;
using UnityEngine.XR;

namespace ExoOneVR
{
    internal sealed class MotionGamepad : IDisposable
    {
        private enum Source { None, RegularGamepad, OpenXR }
        private const string ControllerName = "OpenXR Motion Controllers";
        private static readonly Guid Xbox360 = new Guid("d74a350e-fe8b-4e9e-bbcd-efff16d34115");
        private static readonly string[] AxisNames = { "Left Stick X", "Left Stick Y", "Right Stick X", "Right Stick Y", "Left Trigger", "Right Trigger" };
        private static readonly string[] ButtonNames =
        {
            "A", "B", "X", "Y", "Left Bumper", "Right Bumper", "Back", "Start",
            "Left Stick Click", "Right Stick Click", "D-pad Up", "D-pad Right", "D-pad Down", "D-pad Left"
        };

        private static MotionGamepad active;
        private readonly ManualLogSource log;
        private readonly Harmony patches;
        private readonly List<int> categories = new List<int>();
        private readonly float[] axes = new float[AxisNames.Length];
        private readonly bool[] buttons = new bool[ButtonNames.Length];
        private int definitionId = -1;
        private int layoutId;
        private CustomController controller;
        private Rewired.Player player;
        private Source source;
        private bool released;
        private bool failed;

        public static bool MotionActive { get { return active != null && active.source == Source.OpenXR; } }
        public static GamepadButtons Chord { get; private set; }

        public MotionGamepad(ManualLogSource log)
        {
            this.log = log;
            patches = new Harmony("dev.exoone.vr.motion");
            patches.Patch(AccessTools.Method(typeof(InputManager_Base), "Initialize"),
                prefix: new HarmonyMethod(typeof(MotionGamepad), "PrepareInputManager"));
            active = this;
        }

        private static void PrepareInputManager(InputManager_Base __instance)
        {
            if (active == null || active.failed || __instance.userData == null) return;
            try { active.RegisterMaps(__instance.userData); }
            catch (Exception error)
            {
                active.failed = true;
                active.log.LogWarning("Could not add the motion controller gamepad map. " + error.Message);
            }
        }

        private void RegisterMaps(Rewired.Data.UserData data)
        {
            var previous = data.GetCustomController(ControllerName);
            if (previous != null)
            {
                definitionId = previous.id;
                return;
            }
            var stockMaps = data.GetJoystickMaps(Xbox360);
            if (stockMaps == null || stockMaps.Count == 0)
                throw new InvalidOperationException("The game's default Xbox controller maps are missing.");
            data.AddCustomController();
            var ids = data.GetCustomControllerIds();
            var definition = data.GetCustomControllerById(ids[ids.Length - 1]);
            AccessTools.Property(typeof(Rewired.Data.CustomController_Editor), "name").SetValue(definition, ControllerName, null);
            AccessTools.Property(typeof(Rewired.Data.CustomController_Editor), "descriptiveName").SetValue(definition, ControllerName, null);
            definition.axes.Clear();
            definition.buttons.Clear();
            foreach (string axis in AxisNames)
            {
                definition.AddAxis();
                var item = definition.axes[definition.axes.Count - 1];
                item.name = axis;
                item.range = AxisRange.Full;
                item.min = -1f;
                item.max = 1f;
                item.zero = 0f;
                item.doNotCalibrateRange = true;
            }
            foreach (string button in ButtonNames)
            {
                definition.AddButton();
                definition.buttons[definition.buttons.Count - 1].name = button;
            }
            var layouts = data.GetCustomControllerLayoutIds();
            if (layouts == null || layouts.Length == 0)
            {
                data.AddCustomControllerLayout();
                layouts = data.GetCustomControllerLayoutIds();
            }
            int id = definition.id;
            layoutId = layouts[0];
            categories.Clear();
            foreach (var stock in stockMaps)
            {
                if (stock.layoutId != 0) continue;
                data.CreateCustomControllerMap(stock.categoryId, id, layoutId);
                var map = data.GetCustomControllerMap(stock.categoryId, id, layoutId);
                if (map == null) continue;
                foreach (var binding in stock.actionElementMaps)
                {
                    int index = binding.elementIdentifierId;
                    int element;
                    if (binding.elementType == ControllerElementType.Axis && index >= 0 && index < AxisNames.Length)
                        element = definition.axes[index].elementIdentifierId;
                    else if (binding.elementType == ControllerElementType.Button && index >= AxisNames.Length &&
                        index < AxisNames.Length + ButtonNames.Length)
                        element = definition.buttons[index - AxisNames.Length].elementIdentifierId;
                    else
                        continue;
                    map.actionElementMaps.Add(new ActionElementMap(binding) { elementIdentifierId = element });
                }
                categories.Add(stock.categoryId);
            }
            if (categories.Count == 0)
                throw new InvalidOperationException("The motion controller maps could not be created.");
            definitionId = id;
            log.LogInfo("Motion controllers will use the game's default Xbox action maps.");
        }

        public void Update(bool running)
        {
            if (!running || !ReInput.isReady || failed || definitionId < 0)
            {
                ClearInput();
                ReleaseController();
                return;
            }
            try
            {
                var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                bool leftReady = IsController(left), rightReady = IsController(right);
                var controls = PlayerControls.instance;
                var gamePlayer = controls ? controls.rewiredPlayer : null;
                bool physical = ReInput.controllers.joystickCount != 0 || XInputChord.HasConnectedPad();
                var nextSource = physical ? Source.RegularGamepad : leftReady || rightReady ? Source.OpenXR : Source.None;
                if (nextSource != source || gamePlayer != player)
                {
                    ReleaseController();
                    ClearInput();
                    source = nextSource;
                    player = gamePlayer;
                    if (source != Source.None)
                        log.LogInfo(source == Source.OpenXR ? "Active gamepad input: OpenXR motion controllers." :
                            "Active gamepad input: regular gamepad.");
                }
                if (physical && player != null && player.controllers.joystickCount == 0)
                    AssignRegularGamepad(player);
                if (!MotionActive || player == null) return;
                if (controller == null && !AttachController()) return;
                ReadInput(left, right, leftReady, rightReady);
                if (!released)
                {
                    released = Neutral();
                    if (!released) ZeroOutputs();
                }
            }
            catch (Exception error)
            {
                failed = true;
                ClearInput();
                ReleaseController();
                log.LogWarning("Motion controller input was disabled. " + error.Message);
            }
        }

        private bool AttachController()
        {
            controller = ReInput.controllers.CreateCustomController(definitionId, ControllerName);
            if (controller == null) return false;
            controller.SetAxisUpdateCallback(index => axes[index]);
            controller.SetButtonUpdateCallback(index => buttons[index]);
            player.controllers.AddController(controller, false);
            foreach (int category in categories)
                player.controllers.maps.LoadMap(ControllerType.Custom, controller.id, category, layoutId);
            AccessTools.Method(typeof(PlayerControls), "SetControllerMapsForCurrentGameMode").Invoke(PlayerControls.instance, null);
            return true;
        }

        private static void AssignRegularGamepad(Rewired.Player player)
        {
            foreach (var pad in ReInput.controllers.Joysticks)
            {
                if (ReInput.controllers.IsControllerAssigned(ControllerType.Joystick, pad)) continue;
                player.controllers.AddController(pad, false);
                break;
            }
        }

        private void ReadInput(InputDevice left, InputDevice right, bool leftReady, bool rightReady)
        {
            Vector2 move = Stick(leftReady ? left : right);
            Vector2 orbit = leftReady && rightReady ? Stick(right) : Vector2.zero;
            axes[0] = move.x; axes[1] = move.y;
            axes[2] = orbit.x; axes[3] = orbit.y;
            axes[4] = Number(left, CommonUsages.trigger);
            axes[5] = Number(rightReady ? right : left, CommonUsages.trigger);
            bool leftClick = Pressed(left, CommonUsages.primary2DAxisClick), rightClick = Pressed(right, CommonUsages.primary2DAxisClick);
            bool rightPrimary;
            bool hasFace = right.TryGetFeatureValue(CommonUsages.primaryButton, out rightPrimary);
            bool menu;
            bool hasMenu = left.TryGetFeatureValue(CommonUsages.menuButton, out menu);
            // Controllers without face buttons use the right pad click for A and its menu button for B.
            buttons[0] = hasFace ? rightPrimary : rightReady ? rightClick : Pressed(left, CommonUsages.primaryButton) || leftClick;
            buttons[1] = hasFace ? Pressed(right, CommonUsages.secondaryButton) :
                rightReady ? Pressed(right, CommonUsages.menuButton) : Pressed(left, CommonUsages.secondaryButton);
            buttons[2] = Pressed(left, CommonUsages.primaryButton);
            buttons[3] = Pressed(left, CommonUsages.secondaryButton);
            buttons[4] = Grip(left);
            buttons[5] = Grip(right);
            buttons[7] = hasMenu ? menu : leftReady && leftClick;
            buttons[8] = hasMenu && leftClick;
            buttons[9] = rightClick;
            Chord = (leftClick ? GamepadButtons.LeftStick : GamepadButtons.None) |
                (rightClick ? GamepadButtons.RightStick : GamepadButtons.None);
        }

        private static bool IsController(InputDevice device)
        {
            return device.isValid && (device.characteristics & InputDeviceCharacteristics.Controller) != 0;
        }

        private static Vector2 Stick(InputDevice device)
        {
            Vector2 value;
            return device.TryGetFeatureValue(CommonUsages.primary2DAxis, out value) ? value : Vector2.zero;
        }

        private static bool Pressed(InputDevice device, InputFeatureUsage<bool> feature)
        {
            bool value;
            return device.TryGetFeatureValue(feature, out value) && value;
        }

        private static float Number(InputDevice device, InputFeatureUsage<float> feature)
        {
            float value;
            return device.TryGetFeatureValue(feature, out value) ? Mathf.Clamp01(value) : 0f;
        }

        private static bool Grip(InputDevice device)
        {
            return Number(device, CommonUsages.grip) > .65f || Pressed(device, CommonUsages.gripButton);
        }

        private bool Neutral()
        {
            foreach (float value in axes) if (Mathf.Abs(value) > .15f) return false;
            foreach (bool pressed in buttons) if (pressed) return false;
            return Chord == GamepadButtons.None;
        }

        private void ZeroOutputs()
        {
            Array.Clear(axes, 0, axes.Length);
            Array.Clear(buttons, 0, buttons.Length);
            Chord = GamepadButtons.None;
        }

        private void ClearInput()
        {
            released = false;
            source = Source.None;
            ZeroOutputs();
        }

        private void ReleaseController()
        {
            if (controller != null && ReInput.isReady)
            {
                controller.SetAxisUpdateCallback(null);
                controller.SetButtonUpdateCallback(null);
                ReInput.controllers.DestroyCustomController(controller);
            }
            controller = null;
        }

        public void Dispose()
        {
            ReleaseController();
            ClearInput();
            patches.UnpatchSelf();
            if (active == this) active = null;
        }
    }
}
