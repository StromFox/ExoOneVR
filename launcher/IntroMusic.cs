using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class IntroMusic
{
    private const string DecoderArchive = "vgmstream-r2168-win64.zip";
    private const string DecoderUrl = "https://github.com/vgmstream/vgmstream/releases/download/r2168/vgmstream-win64.zip";
    private const string DecoderSha256 = "692D45070852A35C1FA42726AA3C9DE528E44EEC925D37D99B1074256B99A229";
    private const string ClipSha256 = "8B101CC47FDA243B1C1A74B54BAB14B4552FAC55891A3FBDA196FF8AE8FD6EAE";
    private const int ClipOffset = 81410816;
    private const int ClipSize = 1595104;
    private const int WaveHeaderSize = 44;
    private const int WaveSize = WaveHeaderSize + 65 * 48000 * 2 * sizeof(short);

    public static MemoryStream Load(string gameFolder, string launcherFolder, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var gameAudio = Path.Combine(gameFolder, "EXO ONE_Data", "resources.resource");
        Setup.RejectLinks(gameAudio);
        byte[] clip;
        using (var input = new BinaryReader(File.OpenRead(gameAudio)))
        {
            input.BaseStream.Position = ClipOffset;
            clip = input.ReadBytes(ClipSize);
        }
        using (var input = new MemoryStream(clip, false))
            if (clip.Length != ClipSize || !HasHash(input, ClipSha256))
                throw new InvalidDataException("The Exo One intro track does not match the supported Steam build.");

        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var work = Path.Combine(tempRoot, "ExoOneVR-Music-" + Guid.NewGuid().ToString("N"));
        Setup.RejectLinks(work);
        Directory.CreateDirectory(work);
        try
        {
            var decoder = PrepareDecoder(launcherFolder, work, cancellation);
            var bank = Path.Combine(work, "intro.fsb");
            File.WriteAllBytes(bank, clip);
            var wave = new MemoryStream(WaveSize);
            try
            {
                Run(decoder, "-i -p " + Setup.Quote(bank), work, wave, cancellation);
                LowerVolume(wave);
                return wave;
            }
            catch
            {
                wave.Dispose();
                throw;
            }
        }
        finally
        {
            Setup.RejectLinks(work);
            Directory.Delete(work, true);
        }
    }

    private static string PrepareDecoder(string launcherFolder, string work, CancellationToken cancellation)
    {
        var cache = Path.Combine(launcherFolder, "Dependencies", DecoderArchive);
        Setup.RejectLinks(cache);
        if (!File.Exists(cache))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache));
            var download = cache + "." + Guid.NewGuid().ToString("N") + ".download";
            var curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            try
            {
                Run(curl, "--fail --location --proto =https --proto-redir =https --connect-timeout 10 --max-time 40 --silent " +
                    "--output " + Setup.Quote(download) + " " + Setup.Quote(DecoderUrl), work, null, cancellation);
                using (var package = File.OpenRead(download))
                    if (!HasHash(package, DecoderSha256))
                        throw new InvalidDataException("The downloaded music decoder did not pass its SHA-256 check.");
                cancellation.ThrowIfCancellationRequested();
                try { File.Move(download, cache); }
                catch (IOException) { if (!File.Exists(cache)) throw; }
            }
            finally { File.Delete(download); }
        }

        using (var package = File.OpenRead(cache))
        {
            if (!HasHash(package, DecoderSha256))
                throw new InvalidDataException("The cached music decoder did not pass its SHA-256 check.");
            package.Position = 0;
            using (var zip = new ZipArchive(package, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName != entry.Name || !(entry.Name == "vgmstream-cli.exe" || entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    cancellation.ThrowIfCancellationRequested();
                    entry.ExtractToFile(Path.Combine(work, entry.Name));
                }
            }
        }
        return Path.Combine(work, "vgmstream-cli.exe");
    }

    private static void Run(string executable, string args, string directory, Stream output, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(executable, args)
        {
            WorkingDirectory = directory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = output != null
        };
        using (var process = Process.Start(info))
        using (cancellation.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }))
        {
            if (output != null) process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new IOException("The launcher could not prepare the intro music (" + Path.GetFileName(executable) + " exited with " + process.ExitCode + ").");
        }
    }

    private static bool HasHash(Stream input, string expected)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "") == expected;
    }

    private static void LowerVolume(MemoryStream wave)
    {
        var bytes = wave.GetBuffer();
        if (wave.Length != WaveSize || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 8) != "WAVEfmt " ||
            BitConverter.ToInt16(bytes, 20) != 1 || BitConverter.ToInt16(bytes, 22) != 2 ||
            BitConverter.ToInt32(bytes, 24) != 48000 || BitConverter.ToInt16(bytes, 34) != 16 ||
            Encoding.ASCII.GetString(bytes, 36, 4) != "data")
            throw new InvalidDataException("The intro track could not be decoded as stereo PCM.");
        for (int i = WaveHeaderSize; i < wave.Length; i += sizeof(short))
        {
            int sample = BitConverter.ToInt16(bytes, i) / 4;
            bytes[i] = (byte)sample;
            bytes[i + 1] = (byte)(sample >> 8);
        }
        wave.Position = 0;
    }
}
