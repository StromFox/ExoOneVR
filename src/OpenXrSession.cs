using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.XR;

namespace ExoOneVR
{
    // Unity OpenXR 1.2.8 provider ABI. Unity owns the D3D device, render passes,
    // swapchains and frame submission.
    internal sealed class OpenXrSession : IDisposable
    {
        private readonly ManualLogSource log;
        private readonly NativeEventCallback callback;
        private XRInputSubsystem input;
        private bool loaderLoaded;
        private bool initialized;
        private bool sessionBegun;
        private volatile bool ready;
        private volatile bool stopping;
        private volatile bool terminal;
        private bool disposed;
        private volatile SessionEvent status;

        public enum SessionEvent
        {
            Uninitialized = 0, Idle = 10, Ready, Synchronized, Visible, Focused, Stopping, Exiting, LossPending, InstanceLossPending, RestartRequested
        }

        public XRDisplaySubsystem Display { get; private set; }
        public bool Running { get { return Display != null && Display.running; } }
        public bool Terminal { get { return terminal; } }
        public bool ControllersReady { get; private set; }
        public SessionEvent Status { get { return status; } }

        public OpenXrSession(ManualLogSource log)
        {
            this.log = log;
            callback = OnNativeEvent;
        }

        public void Start(bool enableControllers)
        {
            var displays = new List<XRDisplaySubsystemDescriptor>();
            var inputs = new List<XRInputSubsystemDescriptor>();
            SubsystemManager.GetSubsystemDescriptors(displays);
            SubsystemManager.GetSubsystemDescriptors(inputs);
            var displayDescriptor = displays.Find(x => x.id == "OpenXR Display");
            var inputDescriptor = inputs.Find(x => x.id == "OpenXR Input");
            if (displayDescriptor == null || inputDescriptor == null)
                throw new InvalidOperationException("Unity did not discover the OpenXR subsystem manifest.");

            var loaderPath = Path.Combine(Application.dataPath, "Plugins", "x86_64", "openxr_loader.dll");
            if (!LoadLibrary(loaderPath))
                throw new InvalidOperationException("Unity OpenXR could not load " + loaderPath);
            loaderLoaded = true;
            var proc = GetProcAddress(true);
            if (proc == IntPtr.Zero)
                throw new InvalidOperationException("The OpenXR loader exposes no xrGetInstanceProcAddr.");
            SetProcAddress(proc);
            if (!InitializeSession())
                throw new InvalidOperationException("Unity OpenXR failed to initialize the runtime.");
            initialized = true;
            SetApplicationInfo("Exo One VR", 1, (2021u << 16) | (1u << 8) | 27u);
            SetCallbacks(callback);
            SetRenderMode(0); // Multipass for the game's built-in render pipeline and legacy shaders.
            SetDepthMode(0);
            bool controllerMapsSent = false;
            if (enableControllers)
            {
                try { controllerMapsSent = OpenXrControllerProfiles.Send(); }
                catch (EntryPointNotFoundException error) { log.LogWarning("OpenXR motion controller actions are unavailable. " + error.Message); }
            }

            Display = displayDescriptor.Create();
            input = inputDescriptor.Create();
            if (Display == null || input == null || !CreateSession())
                throw new InvalidOperationException("Could not create an OpenXR graphics session. Check the Unity log for the OpenXR result.");
            if (controllerMapsSent)
            {
                try { ControllersReady = OpenXrControllerProfiles.Attach(); }
                catch (EntryPointNotFoundException error) { log.LogWarning("OpenXR motion controller actions are unavailable. " + error.Message); }
            }
            if (enableControllers)
                log.LogInfo(ControllersReady ? "OpenXR motion controller actions attached." : "The runtime did not accept motion controller actions.");
            Application.onBeforeRender += Pump;
            log.LogInfo("OpenXR graphics session created. Waiting for the runtime to become ready.");
        }

        private void OnNativeEvent(int eventId, ulong payload)
        {
            // Native callbacks can occur while Unity is in the provider. Defer Unity API calls to Pump.
            var sessionEvent = (SessionEvent)eventId;
            if (sessionEvent >= SessionEvent.Idle && sessionEvent <= SessionEvent.RestartRequested)
                status = sessionEvent;
            switch (sessionEvent)
            {
                case SessionEvent.Ready:
                    stopping = false;
                    ready = true;
                    break;
                case SessionEvent.Stopping:
                    ready = false;
                    stopping = true;
                    break;
                case SessionEvent.Exiting:
                case SessionEvent.LossPending:
                case SessionEvent.InstanceLossPending:
                case SessionEvent.RestartRequested:
                    terminal = true;
                    break;
            }
        }

        private void Pump()
        {
            PumpMessages();
            if (stopping && sessionBegun)
                StopSubsystems();
            if (!ready || terminal || sessionBegun)
                return;

            BeginSession();
            sessionBegun = true;
            Display.Start();
            input.Start();
            if (!Display.running || !input.running)
            {
                terminal = true;
                log.LogError("The OpenXR display or input subsystem failed to start.");
                return;
            }
            log.LogInfo("Native OpenXR multipass display and headset input are running.");
        }

        private void StopSubsystems()
        {
            if (input != null && input.running)
                input.Stop();
            if (Running)
                Display.Stop();
            EndSession();
            sessionBegun = false;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Application.onBeforeRender -= Pump;
            if (!loaderLoaded)
                return;
            if (sessionBegun)
            {
                RequestExit();
                StopSubsystems();
            }
            if (input != null)
                input.Destroy();
            if (Display != null)
                Display.Destroy();
            Display = null;
            if (initialized)
            {
                DestroySession();
                SetCallbacks(null);
            }
            UnloadLibrary();
        }

        private const string Provider = "UnityOpenXR";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeEventCallback(int eventId, ulong payload);

        [DllImport(Provider, EntryPoint = "main_LoadOpenXRLibrary", CharSet = CharSet.Ansi)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool LoadLibrary(string path);
        [DllImport(Provider, EntryPoint = "main_UnloadOpenXRLibrary")]
        private static extern void UnloadLibrary();
        [DllImport(Provider, EntryPoint = "NativeConfig_SetApplicationInfo", CharSet = CharSet.Ansi)]
        private static extern void SetApplicationInfo(string name, uint appVersion, uint engineVersion);
        [DllImport(Provider, EntryPoint = "NativeConfig_SetCallbacks")]
        private static extern void SetCallbacks(NativeEventCallback nativeCallback);
        [DllImport(Provider, EntryPoint = "NativeConfig_SetRenderMode")]
        private static extern void SetRenderMode(int mode);
        [DllImport(Provider, EntryPoint = "NativeConfig_SetDepthSubmissionMode")]
        private static extern void SetDepthMode(int mode);
        [DllImport(Provider, EntryPoint = "session_InitializeSession")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool InitializeSession();
        [DllImport(Provider, EntryPoint = "session_CreateSessionIfNeeded")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateSession();
        [DllImport(Provider, EntryPoint = "session_BeginSession")]
        private static extern void BeginSession();
        [DllImport(Provider, EntryPoint = "session_RequestExitSession")]
        private static extern void RequestExit();
        [DllImport(Provider, EntryPoint = "session_EndSession")]
        private static extern void EndSession();
        [DllImport(Provider, EntryPoint = "session_DestroySession")]
        private static extern void DestroySession();
        [DllImport(Provider, EntryPoint = "messagepump_PumpMessageLoop")]
        private static extern void PumpMessages();
        [DllImport(Provider, EntryPoint = "NativeConfig_GetProcAddressPtr")]
        private static extern IntPtr GetProcAddress([MarshalAs(UnmanagedType.I1)] bool original);
        [DllImport(Provider, EntryPoint = "NativeConfig_SetProcAddressPtrAndLoadStage1")]
        private static extern void SetProcAddress(IntPtr proc);
    }
}
