using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace ExoOneVR
{
    internal sealed class TitleMenuVideo : IDisposable
    {
        private readonly ManualLogSource log;
        private VideoPlayer player;

        public Texture Texture { get { return player && player.frame >= 0 ? player.texture : null; } }

        public TitleMenuVideo(GameObject panel, ManualLogSource log)
        {
            this.log = log;
            try
            {
                string path = CacheMovie();
                player = panel.AddComponent<VideoPlayer>();
                player.playOnAwake = false;
                player.source = VideoSource.Url;
                player.url = path;
                player.renderMode = VideoRenderMode.APIOnly;
                player.audioOutputMode = VideoAudioOutputMode.None;
                player.isLooping = true;
                player.prepareCompleted += OnPrepared;
                player.errorReceived += OnError;
                player.loopPointReached += OnLoop;
                player.Prepare();
            }
            catch (Exception error)
            {
                FallBack(error.Message);
            }
        }

        private static string CacheMovie()
        {
            // Unity's Windows video decoder reads the MP4 from a file.
            string cache = Paths.CachePath;
            string path = Path.Combine(cache, "ExoOneVR-MenuPlanet.mp4");
            using (var resource = typeof(TitleMenuVideo).Assembly.GetManifestResourceStream("ExoOneVR.MenuPlanet.mp4"))
            {
                if (resource == null) throw new FileNotFoundException("The bundled 4K menu movie is missing.");
                if (File.Exists(path) && new FileInfo(path).Length == resource.Length)
                {
                    using (var hash = SHA256.Create())
                    using (var file = File.OpenRead(path))
                    {
                        if (hash.ComputeHash(resource).SequenceEqual(hash.ComputeHash(file))) return path;
                    }
                    resource.Position = 0;
                }

                Directory.CreateDirectory(cache);
                // An interrupted write is rejected by the length and hash checks on the next run.
                using (var file = File.Create(path))
                    resource.CopyTo(file);
            }
            return path;
        }

        private void OnPrepared(VideoPlayer prepared)
        {
            log.LogInfo(string.Format("4K menu video ready: {0}x{1}, {2:F2}s.", prepared.width, prepared.height, prepared.length));
            prepared.Play();
        }

        private void OnLoop(VideoPlayer playing)
        {
            log.LogInfo("4K menu video looped.");
        }

        private void OnError(VideoPlayer failed, string error) { FallBack(error); }

        private void FallBack(string error)
        {
            log.LogWarning("Using the original menu video: " + error);
            Dispose();
        }

        public void Dispose()
        {
            if (!player) return;
            player.prepareCompleted -= OnPrepared;
            player.errorReceived -= OnError;
            player.loopPointReached -= OnLoop;
            player.Stop();
            Object.Destroy(player);
            player = null;
        }
    }
}
