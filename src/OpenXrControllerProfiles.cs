using System.IO;
using System.Runtime.InteropServices;
using UnityEngine.XR;

namespace ExoOneVR
{
    // Unity OpenXR 1.2.8's provider accepts the same action-map stream used by its managed loader.
    internal static class OpenXrControllerProfiles
    {
        private const string Provider = "UnityOpenXR";
        private const string Left = "/user/hand/left";
        private const string Right = "/user/hand/right";
        private const int Button = 0;
        private const int Axis = 1;
        private const int Stick = 2;
        private const int Pose = 3;

        private struct Action
        {
            public readonly string Name, Usage, Path, OtherPath;
            public readonly int Type;
            public readonly string[] Hands;

            public Action(string name, string usage, int type, string path, string[] hands = null, string otherPath = null)
            {
                Name = name;
                Usage = usage;
                Type = type;
                Path = path;
                OtherPath = otherPath;
                Hands = hands;
            }
        }

        private static readonly string[] BothHands = { Left, Right };
        private static readonly string[] LeftHand = { Left };
        private static readonly string[] RightHand = { Right };

        public static bool Send()
        {
            if (!InstanceHasChanged()) return false;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(4);
                WriteProfile(writer, "exotouch", "Touch Controller", "/interaction_profiles/oculus/touch_controller",
                    "thumbstick", "squeeze/value", true, "menu/click", true,
                    new Action("primary", "PrimaryButton", Button, "x/click", BothHands, "a/click"),
                    new Action("secondary", "SecondaryButton", Button, "y/click", BothHands, "b/click"));
                WriteProfile(writer, "exoindex", "Index Controller", "/interaction_profiles/valve/index_controller",
                    "thumbstick", "squeeze/value", true, null, false,
                    new Action("primary", "PrimaryButton", Button, "a/click"),
                    new Action("secondary", "SecondaryButton", Button, "b/click"));
                WriteProfile(writer, "exovive", "Vive Controller", "/interaction_profiles/htc/vive_controller",
                    "trackpad", "squeeze/click", false, "menu/click", false);
                WriteProfile(writer, "exowmr", "Windows Mixed Reality Controller", "/interaction_profiles/microsoft/motion_controller",
                    "thumbstick", "squeeze/click", false, "menu/click", false);
                var bytes = stream.ToArray();
                return SendActionData(bytes, (uint)bytes.Length);
            }
        }

        private static void WriteProfile(BinaryWriter writer, string name, string label, string profile,
            string stick, string squeeze, bool analogGrip, string menu, bool leftMenuOnly, params Action[] faceButtons)
        {
            writer.Write(name);
            writer.Write(label);
            writer.Write(profile);
            writer.Write("");
            writer.Write("");
            writer.Write(2);
            var characteristics = InputDeviceCharacteristics.HeldInHand | InputDeviceCharacteristics.TrackedDevice | InputDeviceCharacteristics.Controller;
            writer.Write((int)(characteristics | InputDeviceCharacteristics.Left));
            writer.Write(Left);
            writer.Write((int)(characteristics | InputDeviceCharacteristics.Right));
            writer.Write(Right);
            writer.Write(5 + (menu == null ? 0 : 1) + faceButtons.Length);
            WriteAction(writer, profile, new Action("thumbstick", "Primary2DAxis", Stick, stick));
            WriteAction(writer, profile, new Action("thumbstickclick", "Primary2DAxisClick", Button, stick + "/click"));
            WriteAction(writer, profile, new Action("trigger", "Trigger", Axis, "trigger/value"));
            WriteAction(writer, profile, new Action("grip", analogGrip ? "Grip" : "GripButton", analogGrip ? Axis : Button, squeeze));
            WriteAction(writer, profile, new Action("devicepose", "Device", Pose, "grip/pose"));
            if (menu != null)
                WriteAction(writer, profile, new Action("menu", "MenuButton", Button, menu, leftMenuOnly ? LeftHand : BothHands));
            foreach (var action in faceButtons)
                WriteAction(writer, profile, action);
        }

        private static void WriteAction(BinaryWriter writer, string profile, Action action)
        {
            writer.Write(action.Name);
            writer.Write(action.Usage);
            writer.Write(action.Type);
            writer.Write(1);
            writer.Write(action.Usage);
            if (action.OtherPath == null)
            {
                writer.Write(1);
                WriteBinding(writer, profile, action.Path, action.Hands ?? BothHands);
            }
            else
            {
                writer.Write(2);
                WriteBinding(writer, profile, action.Path, LeftHand);
                WriteBinding(writer, profile, action.OtherPath, RightHand);
            }
        }

        private static void WriteBinding(BinaryWriter writer, string profile, string path, string[] hands)
        {
            writer.Write(profile);
            writer.Write("/input/" + path);
            writer.Write(hands.Length);
            foreach (string hand in hands)
                writer.Write(hand);
        }

        public static bool Attach()
        {
            return CreateActions() && AttachActionSets();
        }

        [DllImport(Provider, EntryPoint = "Input_InstanceHasChanged")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool InstanceHasChanged();

        [DllImport(Provider, EntryPoint = "Input_SendActionDataToProvider")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SendActionData(byte[] bytes, uint length);

        [DllImport(Provider, EntryPoint = "Input_CreateActionsAndSuggestedBindings")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateActions();

        [DllImport(Provider, EntryPoint = "Input_AttachActionSetsToSession")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool AttachActionSets();
    }
}
