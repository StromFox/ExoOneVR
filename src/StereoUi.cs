using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace ExoOneVR
{
    internal sealed class StereoUi
    {
        private readonly List<CanvasState> canvases = new List<CanvasState>();
        private readonly ManualLogSource log;
        private readonly ConfigEntry<bool> hideHudCrosses;
        private float nextScan;
        public readonly int Layer = FindAvailableLayer();

        public StereoUi(ManualLogSource log, ConfigEntry<bool> hideHudCrosses)
        {
            this.log = log;
            this.hideHudCrosses = hideHudCrosses;
        }

        public void Update(Camera uiCamera, Vector3 origin, Quaternion rotation, float distance, float width, bool verbose)
        {
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 0.5f;
                canvases.RemoveAll(x => !x.Canvas);
                foreach (var canvas in Object.FindObjectsOfType<Canvas>())
                {
                    if (!canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace ||
                        (canvas.worldCamera && canvas.worldCamera.targetTexture) || canvases.Exists(x => x.Canvas == canvas))
                        continue;
                    var rect = (RectTransform)canvas.transform;
                    if (rect.rect.width <= 0 || rect.rect.height <= 0)
                        continue;
                    canvases.Add(new CanvasState(canvas, rect));
                    if (verbose)
                        log.LogInfo("Stereo UI: " + canvas.name + " (" + canvas.renderMode + ", " + rect.rect.size + ")");
                }
                foreach (var state in canvases)
                {
                    state.AssignLayer(Layer);
                    if (hideHudCrosses.Value && state.HideCrosses())
                        log.LogInfo("Hidden VR HUD graphic: MiscCanvas/Crosses");
                }
            }

            var center = origin + rotation * (Vector3.forward * distance);
            foreach (var state in canvases)
                if (state.Canvas && state.Canvas.isActiveAndEnabled)
                    state.Place(uiCamera, center, rotation, width);
        }

        public void SetHiddenForIntro(bool hidden)
        {
            foreach (var state in canvases)
                if (state.Canvas) state.SetHiddenForIntro(hidden);
        }

        private static int FindAvailableLayer()
        {
            for (int layer = 31; layer >= 8; layer--)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
                    return layer;
            return LayerMask.NameToLayer("UI");
        }

        public void Restore()
        {
            foreach (var state in canvases)
                if (state.Canvas)
                    state.Restore();
            canvases.Clear();
            nextScan = 0f;
        }

        private sealed class CanvasState
        {
            public readonly Canvas Canvas;
            private readonly RectTransform rect;
            private readonly RenderMode mode;
            private readonly Camera camera;
            private readonly Vector2 layoutSize;
            private readonly Vector2 sizeDelta;
            private readonly Vector3 position;
            private readonly Quaternion rotation;
            private readonly Vector3 scale;
            private readonly Dictionary<GameObject, int> layers = new Dictionary<GameObject, int>();
            private RawImage hiddenCrosses;
            private bool hiddenForIntro;

            public CanvasState(Canvas canvas, RectTransform rect)
            {
                Canvas = canvas;
                this.rect = rect;
                mode = canvas.renderMode;
                camera = canvas.worldCamera;
                layoutSize = rect.rect.size;
                sizeDelta = rect.sizeDelta;
                position = rect.anchoredPosition3D;
                rotation = rect.localRotation;
                scale = rect.localScale;
            }

            public void AssignLayer(int layer)
            {
                foreach (var item in rect.GetComponentsInChildren<Transform>(true))
                {
                    var obj = item.gameObject;
                    if (!layers.ContainsKey(obj))
                        layers.Add(obj, obj.layer);
                    obj.layer = layer;
                }
            }

            public bool HideCrosses()
            {
                if (hiddenCrosses || Canvas.name != "MiscCanvas") return false;
                foreach (var graphic in Canvas.GetComponentsInChildren<RawImage>(true))
                    if (graphic.enabled && graphic.name == "Crosses" && graphic.texture && graphic.texture.name == "crosses")
                    {
                        hiddenCrosses = graphic;
                        hiddenCrosses.enabled = false;
                        return true;
                    }
                return false;
            }

            public void SetHiddenForIntro(bool hidden)
            {
                if (hidden && Canvas.enabled)
                {
                    hiddenForIntro = true;
                    Canvas.enabled = false;
                }
                if (!hidden && hiddenForIntro)
                {
                    hiddenForIntro = false;
                    Canvas.enabled = true;
                }
            }

            public void Place(Camera uiCamera, Vector3 center, Quaternion facing, float width)
            {
                if (Canvas.renderMode != RenderMode.WorldSpace)
                    Canvas.renderMode = RenderMode.WorldSpace;
                if (Canvas.worldCamera != uiCamera)
                    Canvas.worldCamera = uiCamera;
                rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, layoutSize.x);
                rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, layoutSize.y);
                float metersPerPixel = width / layoutSize.x;
                Vector3 pivot = Vector2.Scale(rect.pivot - Vector2.one * 0.5f, layoutSize) * metersPerPixel;
                pivot.z = -Mathf.Clamp(Canvas.sortingOrder, -1000, 1000) * 0.00001f;
                rect.SetPositionAndRotation(center + facing * pivot, facing);
                var parentScale = rect.parent ? rect.parent.lossyScale : Vector3.one;
                rect.localScale = new Vector3(metersPerPixel / NonZero(parentScale.x),
                    metersPerPixel / NonZero(parentScale.y), metersPerPixel / NonZero(parentScale.z));
            }

            private static float NonZero(float value) { return Mathf.Abs(value) > 0.00001f ? value : 1f; }

            public void Restore()
            {
                Canvas.renderMode = mode;
                Canvas.worldCamera = camera;
                rect.sizeDelta = sizeDelta;
                rect.anchoredPosition3D = position;
                rect.localRotation = rotation;
                rect.localScale = scale;
                SetHiddenForIntro(false);
                if (hiddenCrosses) hiddenCrosses.enabled = true;
                foreach (var item in layers)
                    if (item.Key)
                        item.Key.layer = item.Value;
            }
        }
    }
}
