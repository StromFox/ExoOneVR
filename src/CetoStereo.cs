using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ExoOneVR
{
    internal static class CetoStereo
    {
        private static Camera activeCamera;
        private static readonly int frustumCorners = Shader.PropertyToID("_FrustumCorners");

        public static void InstallPatches(Harmony harmony)
        {
            var helpers = new HarmonyMethod(typeof(CetoStereo), "PrepareHelperCamera");
            harmony.Patch(AccessTools.Method(typeof(Ceto.UnderWater), "CreateMaskCameraFor"), transpiler: helpers);
            harmony.Patch(AccessTools.Method(typeof(Ceto.UnderWater), "CreateDepthCameraFor"), transpiler: helpers);
            harmony.Patch(AccessTools.Method(typeof(Ceto.PlanarReflection), "CreateReflectionCameraFor"), transpiler: helpers);
            harmony.Patch(AccessTools.Method(typeof(Ceto.UnderWaterPostEffect), "CustomGraphicsBlit"),
                prefix: new HarmonyMethod(typeof(CetoStereo), "SetUnderwaterFrustum"));
        }

        public static void BeginEye(Camera camera)
        {
            var ocean = Ceto.Ocean.Instance;
            if (!ocean || !ocean.isActiveAndEnabled)
                return;

            activeCamera = camera;
            var data = ocean.FindCameraData(camera);
            // Ceto marks these views current once per camera. Exo One reuses the camera for both eyes.
            if (data.mask != null) data.mask.ClearUpdatedViews();
            if (data.depth != null) data.depth.ClearUpdatedViews();
            if (data.projection != null) data.projection.ClearUpdatedViews();
            if (data.overlay != null) data.overlay.ClearUpdatedViews();
            if (data.reflection != null) data.reflection.ClearUpdatedViews();
        }

        public static void EndEye()
        {
            activeCamera = null;
        }

        private static IEnumerable<CodeInstruction> PrepareHelperCamera(IEnumerable<CodeInstruction> instructions)
        {
            var setter = AccessTools.PropertySetter(typeof(Camera), "fieldOfView");
            var helperSetter = AccessTools.Method(typeof(CetoStereo), "SetHelperFieldOfView");
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(setter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = helperSetter;
                }
                yield return instruction;
            }
        }

        private static void SetHelperFieldOfView(Camera camera, float value)
        {
            // These offscreen passes inherit the current eye's projection from the stock ocean renderer.
            if (activeCamera)
                camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.fieldOfView = value;
        }

        private static void SetUnderwaterFrustum(Ceto.UnderWaterPostEffect __instance, Material mat, int pass)
        {
            if (pass != 0 || !activeCamera || activeCamera.gameObject != __instance.gameObject || activeCamera.orthographic)
                return;

            // The stock post effect builds symmetric rays from FOV and aspect. OpenXR supplies off-center frusta.
            var inverse = activeCamera.projectionMatrix.inverse;
            var rotation = activeCamera.transform.rotation;
            var far = activeCamera.farClipPlane;
            var rays = new Matrix4x4();
            rays.SetRow(0, FarRay(inverse, rotation, far, -1f, 1f));
            rays.SetRow(1, FarRay(inverse, rotation, far, 1f, 1f));
            rays.SetRow(2, FarRay(inverse, rotation, far, 1f, -1f));
            rays.SetRow(3, FarRay(inverse, rotation, far, -1f, -1f));
            mat.SetMatrix(frustumCorners, rays);
        }

        private static Vector3 FarRay(Matrix4x4 inverse, Quaternion rotation, float far, float x, float y)
        {
            var nearCorner = inverse.MultiplyPoint(new Vector3(x, y, -1f));
            // Unity projects camera-space points down -Z. The transform's forward points down +Z.
            return rotation * new Vector3(nearCorner.x, nearCorner.y, -nearCorner.z) * (far / -nearCorner.z);
        }
    }
}
