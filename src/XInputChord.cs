using System;
using System.Runtime.InteropServices;

namespace ExoOneVR
{
    [Flags]
    internal enum GamepadButtons : ushort
    {
        None = 0, DpadUp = 0x0001, DpadDown = 0x0002, DpadLeft = 0x0004, DpadRight = 0x0008,
        Start = 0x0010, Back = 0x0020, LeftStick = 0x0040, RightStick = 0x0080,
        LeftShoulder = 0x0100, RightShoulder = 0x0200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000
    }

    internal sealed class XInputChord
    {
        private const uint NativePads = 4;
        private readonly bool[] held = new bool[5];
        private readonly float[] previousPress = { -1f, -1f, -1f, -1f, -1f };

        public static bool HasConnectedPad()
        {
            State ignored;
            for (uint pad = 0; pad < NativePads; pad++)
                if (GetState(pad, out ignored) == 0) return true;
            return false;
        }

        public bool Pressed(GamepadButtons buttons)
        {
            return Poll(buttons, 0f, 0f, GamepadButtons.None);
        }

        public bool DoublePressed(GamepadButtons buttons, float now, float window, GamepadButtons ignoredWhileHeld)
        {
            return Poll(buttons, now, window, ignoredWhileHeld);
        }

        private bool Poll(GamepadButtons buttons, float now, float window, GamepadButtons ignoredWhileHeld)
        {
            if (buttons == GamepadButtons.None)
                return false;
            bool pressed = false;
            for (uint pad = 0; pad < held.Length; pad++)
            {
                State state = new State { Buttons = MotionGamepad.Chord };
                bool connected = pad == NativePads ? MotionGamepad.MotionActive : GetState(pad, out state) == 0;
                var down = connected && (state.Buttons & buttons) == buttons;
                if (!connected || (state.Buttons & ignoredWhileHeld) != 0)
                    previousPress[pad] = -1f;
                else if (down && !held[pad])
                {
                    bool triggered = window <= 0f || (previousPress[pad] >= 0f && now - previousPress[pad] <= window);
                    pressed |= triggered;
                    previousPress[pad] = triggered ? -1f : now;
                }
                held[pad] = down;
            }
            return pressed;
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct State
        {
            [FieldOffset(4)] public GamepadButtons Buttons;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint GetState(uint index, out State state);
    }
}
