using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class ReleaseUpdate
{
    private const string Repository = "StromFox/ExoOneVR";
    private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private const int MaxInstallerBytes = 32 * 1024 * 1024;
    private static readonly Regex Tag = new Regex(@"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256 = new Regex(@"\Asha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant);

    public readonly Version Version;
    public readonly string Notes;
    private readonly Uri assetUrl;
    private readonly long size;
    private readonly string digest;

    private ReleaseUpdate(Version version, Release release, Asset asset, string digest)
    {
        Version = version;
        Notes = (release.body ?? "").Trim();
        assetUrl = new Uri(asset.browser_download_url);
        size = asset.size;
        this.digest = digest;
    }

    public static ReleaseUpdate Check(string currentVersion)
    {
        try
        {
            using (var data = new MemoryStream())
            {
                Read(new Uri(Latest), data, 512 * 1024, true, null);
                return Parse(Encoding.UTF8.GetString(data.ToArray()), Version.Parse(currentVersion));
            }
        }
        catch (WebException error)
        {
            using (var response = error.Response as HttpWebResponse)
                if (response != null && response.StatusCode == HttpStatusCode.NotFound) return null;
            throw new InvalidOperationException("GitHub could not be reached. You can keep using your installed version.", error);
        }
    }

    internal static ReleaseUpdate Parse(string json, Version current)
    {
        var release = new JavaScriptSerializer().Deserialize<Release>(json);
        Version version;
        if (release == null || release.draft || release.prerelease || !Tag.IsMatch(release.tag_name ?? "") ||
            !Version.TryParse(release.tag_name.Substring(1), out version) || version <= current)
            return null;
        var name = "Exo-One-VR-Launcher-" + version.ToString(3) + ".exe";
        var assets = (release.assets ?? new Asset[0]).Where(asset => asset != null && asset.name == name).ToArray();
        if (assets.Length != 1) return null;
        var installer = assets[0];
        var fingerprint = Sha256.Match(installer.digest ?? "");
        var expectedUrl = "https://github.com/" + Repository + "/releases/download/" + release.tag_name + "/" + name;
        if (installer.state != "uploaded" || installer.size <= 0 || installer.size > MaxInstallerBytes ||
            installer.browser_download_url != expectedUrl || !fingerprint.Success)
            return null;
        return new ReleaseUpdate(version, release, installer, fingerprint.Groups[1].Value);
    }

    public void Download(string path, IProgress<InstallProgress> progress)
    {
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Read(assetUrl, output, size, false, progress);
            Verify(output);
        }
        var assembly = AssemblyName.GetAssemblyName(path);
        if (assembly.Name != "Exo-One-VR-Launcher-" + Version.ToString(3) ||
            assembly.Version != new Version(Version.Major, Version.Minor, Version.Build, 0))
            throw new InvalidDataException("The downloaded launcher version does not match the release.");
    }

    internal void Verify(Stream installer)
    {
        if (installer.Length != size) throw new InvalidDataException("The update download was incomplete.");
        installer.Position = 0;
        using (var sha = SHA256.Create())
        {
            var actual = BitConverter.ToString(sha.ComputeHash(installer)).Replace("-", "");
            if (!string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update failed its SHA-256 check.");
        }
    }

    private static void Read(Uri address, Stream target, long limit, bool api, IProgress<InstallProgress> progress)
    {
        if ((int)ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var deadline = Stopwatch.StartNew();
        for (int redirect = 0; redirect < 5; redirect++)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.AllowAutoRedirect = false;
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.UserAgent = "Exo-One-VR-Launcher/" + Setup.Version;
            request.Accept = api ? "application/vnd.github+json" : "application/octet-stream";
            if (api) request.Headers["X-GitHub-Api-Version"] = "2026-03-10";
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (!api && (int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                {
                    Uri next;
                    if (!Uri.TryCreate(address, response.Headers["Location"] ?? "", out next) ||
                        next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                        (next.Host != "release-assets.githubusercontent.com" && next.Host != "objects.githubusercontent.com"))
                        throw new InvalidDataException("GitHub redirected the update to an unexpected address.");
                    address = next;
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                    throw new InvalidDataException("GitHub returned an unexpected update response.");
                using (var input = response.GetResponseStream())
                {
                    var buffer = new byte[65536];
                    int count;
                    int reported = -1;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (target.Length + count > limit || deadline.Elapsed.TotalSeconds > 45)
                            throw new InvalidDataException("The update exceeded its download limit.");
                        target.Write(buffer, 0, count);
                        int percent = (int)(100L * target.Length / limit);
                        if (progress != null && percent != reported)
                        {
                            progress.Report(new InstallProgress(Math.Min(percent, 99), "Downloading the launcher"));
                            reported = percent;
                        }
                    }
                }
                return;
            }
        }
        throw new InvalidDataException("GitHub redirected the update too many times.");
    }

    private sealed class Release
    {
        public string tag_name { get; set; }
        public string body { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public Asset[] assets { get; set; }
    }

    private sealed class Asset
    {
        public string name { get; set; }
        public string state { get; set; }
        public string digest { get; set; }
        public long size { get; set; }
        public string browser_download_url { get; set; }
    }
}
