using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ExoOneVR
{
    // Unity 2021.1 repeatedly allocates dynamic particle geometry on this AMD D3D11
    // driver. It can exhaust process commit even in the stock flatscreen renderer.
    [DefaultExecutionOrder(30000)]
    internal sealed class ParticleCompatibility : MonoBehaviour
    {
        internal const string AffectedDriverVersion = "32.0.32029.2010";
        private ParticleSystem[] systems = new ParticleSystem[0];
        private JupiterParticleMeshes jupiterMeshes;
        private float scanAfter;
        private Scene scannedScene;
        private Scene scannedWormhole;
        public bool ForSagan { private get; set; }
        public bool ForTransitions { private get; set; }
        public bool ForLevels { private get; set; }

        internal static bool IsAffectedDriver()
        {
            if (SystemInfo.graphicsDeviceVendorID != 0x1002)
                return false;

            IntPtr driver = GetModuleHandle("amdxx64.dll");
            if (driver == IntPtr.Zero)
                return false;

            var path = new StringBuilder(1024);
            uint length = GetModuleFileName(driver, path, (uint)path.Capacity);
            if (length == 0 || length >= path.Capacity)
                return false;

            var version = FileVersionInfo.GetVersionInfo(path.ToString());
            return string.Format("{0}.{1}.{2}.{3}", version.FileMajorPart, version.FileMinorPart,
                version.FileBuildPart, version.FilePrivatePart) == AffectedDriverVersion;
        }

        private void LateUpdate()
        {
            var scene = SceneManager.GetActiveScene();
            var wormhole = SceneManager.GetSceneByName("WormholeSimple");
            bool stopSaganParticles = ForSagan && scene.name == "Sagan4";
            bool stopIceWorldParticles = ForTransitions && scene.name == "IceWorldMM";
            bool stopWormholeParticles = ForTransitions && wormhole.isLoaded;
            bool hideLevelParticles = ForLevels && IsLevelWithParticleGrowth(scene.name);
            bool instanceJupiterParticles = ForLevels && scene.name == "Jupiter" && SystemInfo.supportsInstancing;
            if (instanceJupiterParticles && (jupiterMeshes == null || scene != scannedScene))
            {
                ReleaseJupiterMeshes();
                jupiterMeshes = new JupiterParticleMeshes();
                scanAfter = 0f;
            }
            else if (!instanceJupiterParticles && jupiterMeshes != null)
                ReleaseJupiterMeshes();

            if (!stopSaganParticles && !stopIceWorldParticles && !stopWormholeParticles && !hideLevelParticles && !instanceJupiterParticles)
            {
                if (systems.Length != 0)
                    systems = new ParticleSystem[0];
                scanAfter = 0f;
                return;
            }

            float now = Time.unscaledTime;
            if (scene != scannedScene || wormhole != scannedWormhole || now >= scanAfter)
            {
                scannedScene = scene;
                scannedWormhole = wormhole;
                systems = FindObjectsOfType<ParticleSystem>();
                scanAfter = now + 0.25f;
                if (instanceJupiterParticles)
                    jupiterMeshes.Apply(systems, scene);
                if (hideLevelParticles)
                {
                    // Keep timers and gameplay callbacks active while avoiding the affected draws.
                    foreach (var system in systems)
                    {
                        if (!system || system.gameObject.scene != scene) continue;
                        var renderer = system.GetComponent<ParticleSystemRenderer>();
                        if (renderer && renderer.enabled) renderer.enabled = false;
                    }
                }
            }

            var sequence = stopWormholeParticles ? SimpleWormHole.instance : null;
            var whiteout = sequence ? sequence.whiteoutParticle : null;
            foreach (var system in systems)
            {
                // The stock wormhole loads additively while Sagan4 is still active. Its
                // whiteout particle clock controls when the game advances to the next planet.
                if (!system) continue;
                var owner = system.gameObject.scene;
                bool stop = (stopSaganParticles || stopIceWorldParticles) && owner == scene ||
                    stopWormholeParticles && whiteout && owner == wormhole && system != whiteout;
                if (stop && (system.isPlaying || system.particleCount != 0))
                    system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (system == whiteout)
                {
                    // Keep the stock whiteout clock and billboard while avoiding trail geometry.
                    var trails = system.trails;
                    if (trails.enabled) trails.enabled = false;
                }
            }
        }

        private void OnDestroy() { ReleaseJupiterMeshes(); }

        private void ReleaseJupiterMeshes()
        {
            if (jupiterMeshes == null) return;
            jupiterMeshes.Dispose();
            jupiterMeshes = null;
        }

        private static bool IsLevelWithParticleGrowth(string scene)
        {
            switch (scene)
            {
                case "PlanetOcean":
                case "RedOcean":
                case "PlanetJungle":
                case "GasGiant":
                case "MonolithPlanet":
                case "Comet":
                case "TidalLocked":
                case "IslandWorld":
                case "CoastalPlanet":
                    return true;
                default:
                    return false;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetModuleFileName(IntPtr module, StringBuilder path, uint capacity);
    }
}
