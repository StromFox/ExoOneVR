using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;

namespace ExoOneVR
{
    internal sealed class StereoVideo
    {
        private readonly List<Screen> screens = new List<Screen>();
        private readonly ManualLogSource log;
        private readonly int layer;
        private readonly ConfigEntry<bool> showIntro;
        private const float LegacyIntroDistanceMeters = 2.8f;
        private const float LegacyIntroWidthMeters = 2.4f;
        private const float MenuFadeStart = 4.45f;
        private const float MenuFadeEnd = 5.35f;
        private Texture2D introBackdrop;
        private bool attemptedBackdrop;
        private float titleStartedAt = -1f;
        private CanvasGroup hiddenMenu;
        private CanvasGroup lockedMenu;
        private float menuAlpha;
        private bool menuWasInteractive;
        private bool menuBlockedRaycasts;
        private string titlePhase;
        private float titleElapsed;
        private float nextScan;
        public bool ShowingTitleBackdrop { get; private set; }
        public bool HidesStockCanvases { get; private set; }
        public float CinematicCameraDepth { get; private set; }

        public StereoVideo(ManualLogSource log, int layer, ConfigEntry<bool> showIntro)
        {
            this.log = log;
            this.layer = layer;
            this.showIntro = showIntro;
        }

        public void Update(Camera uiCamera, Vector3 origin, Quaternion introRotation, Quaternion canvasRotation,
            Quaternion videoRotation, float distanceMeters, float widthMeters, float worldScale)
        {
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 0.25f;
                for (int i = screens.Count - 1; i >= 0; i--)
                {
                    if (screens[i].Player && screens[i].Player.isActiveAndEnabled)
                        continue;
                    screens[i].Restore();
                    screens.RemoveAt(i);
                }
                foreach (var player in Object.FindObjectsOfType<VideoPlayer>())
                {
                    if (!player.isActiveAndEnabled || !player.targetCamera || player.targetCamera.targetTexture ||
                        player.targetCamera3DLayout != Video3DLayout.No3D ||
                        (player.renderMode != VideoRenderMode.CameraNearPlane && player.renderMode != VideoRenderMode.CameraFarPlane) ||
                        screens.Exists(screen => screen.Player == player))
                        continue;
                    screens.Add(new Screen(player, layer, log));
                    log.LogInfo("Cinematic video routed to a world-space panel: " + player.name);
                }
            }

            bool keepMenuLocked = false;
            titlePhase = null;
            ShowingTitleBackdrop = false;
            HidesStockCanvases = false;
            CinematicCameraDepth = float.NegativeInfinity;
            foreach (var screen in screens)
            {
                if (!screen.Player || !screen.Player.isActiveAndEnabled)
                    continue;
                bool isTitle = screen.IsTitle;
                var presentation = new TitlePresentation { Brightness = 1f };
                if (isTitle)
                    presentation = GetTitlePresentation();
                var direction = presentation.IntroPlacement ? introRotation : isTitle ? canvasRotation : videoRotation;
                float distance = ((presentation.IntroPlacement ? LegacyIntroDistanceMeters : distanceMeters) + .08f) * worldScale;
                float width = (presentation.IntroPlacement ? LegacyIntroWidthMeters : widthMeters) * worldScale * 1.15f;
                var position = origin + direction * (Vector3.forward * distance);
                screen.Place(uiCamera, position, direction, distance, width, isTitle, presentation);
                ShowingTitleBackdrop |= isTitle && screen.Visible;
                var source = screen.Player.targetCamera;
                if (screen.Visible && !isTitle && screen.Player.targetCameraAlpha > 0f && source && source.isActiveAndEnabled && source != uiCamera)
                    CinematicCameraDepth = Mathf.Max(CinematicCameraDepth, source.depth);
                screen.ShowCredit(screen.Visible ? presentation.CreditOpacity : 0f, width);
                if (presentation.LockMenu)
                {
                    keepMenuLocked = true;
                    HidesStockCanvases |= presentation.MenuOpacity <= 0f;
                    CoverMenu(UIManager.instance.startMenuCanvasGroup, presentation.MenuOpacity);
                }
            }
            if (!keepMenuLocked) UnlockMenu();
        }

        private TitlePresentation GetTitlePresentation()
        {
            if (!attemptedBackdrop)
            {
                attemptedBackdrop = true;
                if (showIntro.Value) introBackdrop = LoadBackdrop("IntroBackdrop");
            }
            var display = new TitlePresentation { Brightness = 1f };
            var menu = UIManager.instance ? UIManager.instance.startMenuCanvasGroup : null;
            if (!showIntro.Value || !introBackdrop)
                return display;
            display.IntroPlacement = titleStartedAt < 0f;
            if (display.IntroPlacement) display.Brightness = 0f;
            if (!menu || !menu.gameObject.activeInHierarchy)
                return display;
            float now = Time.unscaledTime;
            if (titleStartedAt < 0f)
            {
                if (menu.alpha <= 0f) return display;
                titleStartedAt = now;
                log.LogInfo("Showing StromFox Presents Exo One VR before the stock menu.");
            }
            float elapsed = now - titleStartedAt;
            display.IntroPlacement = elapsed < MenuFadeStart;
            if (elapsed >= MenuFadeEnd) return display;

            display.LockMenu = true;
            display.MenuOpacity = Fade(elapsed, MenuFadeStart, MenuFadeEnd);
            if (elapsed < MenuFadeStart)
            {
                display.Picture = introBackdrop;
                display.Brightness = Fade(elapsed, 0f, .95f) * (1f - Fade(elapsed, 3.28f, 4.28f));
                display.CreditOpacity = Fade(elapsed, .58f, 1.58f) * (1f - Fade(elapsed, 3.08f, 4.12f));
                display.IntroMotion = Mathf.Clamp01(elapsed / MenuFadeStart);
            }
            else
                display.Brightness = display.MenuOpacity;
            titlePhase = elapsed < 4.28f ? "cinematic" : elapsed < MenuFadeStart ? "black" : "menu-fade";
            titleElapsed = elapsed;
            return display;
        }

        private static float Fade(float time, float start, float end)
        {
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, time));
        }

        private void CoverMenu(CanvasGroup menu, float opacity)
        {
            if (lockedMenu != menu)
            {
                UnlockMenu();
                lockedMenu = menu;
                menuWasInteractive = menu.interactable;
                menuBlockedRaycasts = menu.blocksRaycasts;
            }
            menu.interactable = false;
            menu.blocksRaycasts = false;
            if (hiddenMenu != menu)
            {
                RestoreFrame();
                hiddenMenu = menu;
                menuAlpha = menu.alpha;
            }
            menu.alpha = menuAlpha * opacity;
        }

        private void UnlockMenu()
        {
            if (lockedMenu)
            {
                lockedMenu.interactable = menuWasInteractive;
                lockedMenu.blocksRaycasts = menuBlockedRaycasts;
            }
            lockedMenu = null;
        }

        public void RestoreFrame()
        {
            if (hiddenMenu) hiddenMenu.alpha = menuAlpha;
            hiddenMenu = null;
        }

        public void ReanchorTitle()
        {
            foreach (var screen in screens)
                screen.ReanchorTitle();
        }

        private Texture2D LoadBackdrop(string name)
        {
            using (var stream = typeof(StereoVideo).Assembly.GetManifestResourceStream("ExoOneVR." + name + ".png"))
            {
                if (stream == null) return null;
                using (var data = new MemoryStream())
                {
                    stream.CopyTo(data);
                    var texture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    if (!texture.LoadImage(data.ToArray(), true))
                    {
                        Object.Destroy(texture);
                        log.LogWarning("Could not load the VR title backdrop.");
                        return null;
                    }
                    log.LogInfo("Loaded StromFox " + name + " " + texture.width + "x" + texture.height + ".");
                    return texture;
                }
            }
        }

        public void Restore()
        {
            RestoreFrame();
            UnlockMenu();
            titlePhase = null;
            ShowingTitleBackdrop = false;
            HidesStockCanvases = false;
            foreach (var screen in screens)
                screen.Restore();
            screens.Clear();
            nextScan = 0f;
        }

        public void LogPanels(StringBuilder report)
        {
            if (titlePhase != null && hiddenMenu)
                report.AppendLine(string.Format("Title sequence: {0}, elapsed={1:F3}, menu alpha={2:F3}, interactive={3}",
                    titlePhase, titleElapsed, hiddenMenu.alpha, hiddenMenu.interactable));
            foreach (var screen in screens)
                screen.LogPanel(report);
        }

        private struct TitlePresentation
        {
            public Texture Picture;
            public float Brightness;
            public float CreditOpacity;
            public float MenuOpacity;
            public float IntroMotion;
            public bool IntroPlacement;
            public bool LockMenu;
        }

        private sealed class Screen
        {
            public readonly VideoPlayer Player;
            private readonly VideoRenderMode mode;
            private readonly ManualLogSource log;
            private readonly Canvas canvas;
            private readonly RectTransform rect;
            private readonly RawImage image;
            private readonly int layer;
            private CanvasGroup credit;
            private TitleVideoUpscaler titleUpscaler;
            private TitleMenuVideo menuVideo;
            private bool titleAnchored;
            private bool anchoredForIntro;
            private float anchoredDistance;
            public bool IsTitle { get { return Player && Player.clip && Player.clip.name == "TitleSphere"; } }
            public bool Visible { get { return image && image.enabled; } }

            public Screen(VideoPlayer player, int layer, ManualLogSource log)
            {
                Player = player;
                mode = player.renderMode;
                this.log = log;
                this.layer = layer;
                var panel = new GameObject("Exo One VR cinematic", typeof(RectTransform), typeof(Canvas), typeof(RawImage));
                panel.layer = layer;
                SceneManager.MoveGameObjectToScene(panel, player.gameObject.scene);
                canvas = panel.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.sortingOrder = -100;
                rect = (RectTransform)panel.transform;
                image = panel.GetComponent<RawImage>();
                image.raycastTarget = false;
                image.enabled = false;
                player.errorReceived += LogError;
                // New Game reuses the title's player for another clip. Use the decoder's own texture
                // so that a change of movie does not keep the previous clip's render target or aspect.
                player.renderMode = VideoRenderMode.APIOnly;
            }

            public void Place(Camera uiCamera, Vector3 position, Quaternion rotation, float distance, float width,
                bool isTitle, TitlePresentation display)
            {
                if (!Player || !canvas)
                    return;
                if (isTitle)
                {
                    if (menuVideo == null) menuVideo = new TitleMenuVideo(canvas.gameObject, log);
                }
                else ReleaseMenuVideo();
                var texture = Player.texture;
                image.enabled = texture && (Player.isPlaying || Player.isPaused) && Player.frame >= 0;
                if (!image.enabled)
                {
                    titleAnchored = false;
                    return;
                }
                float light = display.Brightness;
                image.color = new Color(light, light, light, isTitle ? 1f : Player.targetCameraAlpha);
                canvas.worldCamera = uiCamera;
                var picture = display.Picture ? display.Picture : texture;
                bool showingMenu = isTitle && !display.IntroPlacement && !display.Picture;
                var menuPicture = showingMenu && menuVideo != null ? menuVideo.Texture : null;
                if (menuPicture)
                {
                    picture = menuPicture;
                    ReleaseTitleUpscaler();
                }
                else if (showingMenu)
                {
                    if (titleUpscaler == null) titleUpscaler = new TitleVideoUpscaler();
                    picture = titleUpscaler.Render(texture, Player.frame);
                }
                image.texture = picture;
                float inset = display.IntroMotion * .025f;
                // Center crop the 16:9 movie to the original 4:3 menu panel.
                image.uvRect = menuPicture ? new Rect(.125f, 0f, .75f, 1f) :
                    new Rect(inset * .72f, inset, 1f - 2f * inset, 1f - 2f * inset);
                float aspect;
                if (menuPicture)
                    aspect = 4f / 3f;
                else if (display.Picture)
                    aspect = (float)display.Picture.width / display.Picture.height;
                else
                {
                    uint pixelWidth = Player.pixelAspectRatioNumerator;
                    uint pixelHeight = Player.pixelAspectRatioDenominator;
                    float pixelAspect = pixelWidth > 0 && pixelHeight > 0 ? (float)pixelWidth / pixelHeight : 1f;
                    uint frameWidth = Player.width;
                    uint frameHeight = Player.height;
                    aspect = (frameWidth > 0 && frameHeight > 0 ? (float)frameWidth / frameHeight :
                        (float)texture.width / texture.height) * pixelAspect;
                }
                if (isTitle) width *= 1.65f;
                var size = new Vector2(width, width / aspect);
                if (rect.sizeDelta != size)
                    rect.sizeDelta = size;
                // The title holds its world-space pose until the fade moves it to the menu distance.
                // Other cinematics continue to follow the stock camera independently of the headset.
                if (!isTitle || !titleAnchored || anchoredForIntro != display.IntroPlacement || anchoredDistance != distance)
                {
                    rect.SetPositionAndRotation(position, rotation);
                    titleAnchored = isTitle;
                    anchoredForIntro = display.IntroPlacement;
                    anchoredDistance = distance;
                }
            }

            public void ReanchorTitle() { titleAnchored = false; }

            private void ReleaseMenuVideo()
            {
                if (menuVideo != null)
                {
                    menuVideo.Dispose();
                    menuVideo = null;
                }
                ReleaseTitleUpscaler();
            }

            private void ReleaseTitleUpscaler()
            {
                if (titleUpscaler == null) return;
                titleUpscaler.Dispose();
                titleUpscaler = null;
            }

            public void ShowCredit(float alpha, float width)
            {
                if (alpha <= 0f)
                {
                    if (credit) credit.gameObject.SetActive(false);
                    return;
                }
                if (!credit)
                {
                    var title = new GameObject("StromFox Presents", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
                    title.layer = layer;
                    title.transform.SetParent(rect, false);
                    var stack = title.GetComponent<Canvas>();
                    stack.overrideSorting = true;
                    stack.sortingOrder = 2000;
                    var box = (RectTransform)title.transform;
                    box.sizeDelta = new Vector2(960f, 540f);
                    box.localPosition = new Vector3(0f, 0f, -.12f);
                    credit = title.GetComponent<CanvasGroup>();
                    credit.blocksRaycasts = false;
                    credit.interactable = false;
                    var font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                    AddCreditText(box, font, "S T R O M F O X   P R E S E N T S", 19, 112f, new Color(.67f, .86f, .94f));
                    AddCreditText(box, font, "E X O   O N E   V R", 62, 47f, Color.white);
                    var rule = new GameObject("Title rule", typeof(RectTransform), typeof(Image));
                    rule.layer = layer;
                    rule.transform.SetParent(box, false);
                    var line = rule.GetComponent<Image>();
                    line.color = new Color(.37f, .69f, .82f, .6f);
                    line.raycastTarget = false;
                    line.rectTransform.sizeDelta = new Vector2(108f, 1.8f);
                    line.rectTransform.anchoredPosition = new Vector2(0f, -7f);
                }
                credit.transform.localScale = Vector3.one * (width * 1.55f / 960f);
                credit.alpha = alpha;
                credit.gameObject.SetActive(true);
            }

            private void AddCreditText(RectTransform parent, Font font, string label, int fontSize, float height, Color color)
            {
                var node = new GameObject(label, typeof(RectTransform), typeof(Text));
                node.layer = layer;
                node.transform.SetParent(parent, false);
                var text = node.GetComponent<Text>();
                text.font = font;
                text.text = label;
                text.fontSize = fontSize;
                text.color = color;
                text.alignment = TextAnchor.MiddleCenter;
                text.raycastTarget = false;
                text.rectTransform.sizeDelta = new Vector2(920f, 110f);
                text.rectTransform.anchoredPosition = new Vector2(0f, height);
            }

            public void LogPanel(StringBuilder report)
            {
                if (Player && image && image.enabled && image.texture)
                    report.AppendLine(string.Format("Video panel {0}: position={1}, rotation={2}, aspect={3:0.0000}, source={4}x{5}",
                        Player.name, rect.position.ToString("F5"), rect.rotation.ToString("F5"), rect.sizeDelta.x / rect.sizeDelta.y,
                        image.texture.width, image.texture.height));
            }

            private void LogError(VideoPlayer player, string error) { log.LogWarning("Video player " + player.name + ": " + error); }

            public void Restore()
            {
                ReleaseMenuVideo();
                if (Player)
                {
                    Player.errorReceived -= LogError;
                    if (Player.renderMode == VideoRenderMode.APIOnly)
                        Player.renderMode = mode;
                }
                if (canvas)
                    Object.Destroy(canvas.gameObject);
            }
        }
    }
}
