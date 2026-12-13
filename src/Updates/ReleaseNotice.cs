using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SP2MissileOptimization
{
    internal sealed class ReleaseNumber : IComparable<ReleaseNumber>
    {
        private static readonly Regex Format = new Regex(
            @"\Av?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        private readonly string[] _core;
        private readonly string[] _prerelease;
        internal readonly string Label;
        internal bool Prerelease => _prerelease.Length > 0;

        private ReleaseNumber(string label, Match match)
        {
            Label = label.TrimStart('v');
            _core = new[] { match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value };
            _prerelease = match.Groups[4].Value.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
        }

        internal static ReleaseNumber Parse(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128) return null;
            Match match = Format.Match(value);
            if (!match.Success) return null;
            var number = new ReleaseNumber(value, match);
            return number._prerelease.Any(x => x.Length > 1 && x[0] == '0' && x.All(char.IsDigit)) ? null : number;
        }

        public int CompareTo(ReleaseNumber other)
        {
            for (int i = 0; i < _core.Length; i++)
            {
                int order = CompareNumeric(_core[i], other._core[i]);
                if (order != 0) return order;
            }
            if (Prerelease != other.Prerelease) return Prerelease ? -1 : 1;
            for (int i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
            {
                string a = _prerelease[i], b = other._prerelease[i];
                bool numericA = a.All(char.IsDigit), numericB = b.All(char.IsDigit);
                if (numericA != numericB) return numericA ? -1 : 1;
                int order = numericA ? CompareNumeric(a, b) : string.CompareOrdinal(a, b);
                if (order != 0) return order;
            }
            return _prerelease.Length.CompareTo(other._prerelease.Length);
        }

        private static int CompareNumeric(string a, string b) =>
            a.Length == b.Length ? string.CompareOrdinal(a, b) : a.Length.CompareTo(b.Length);
    }

    internal sealed class ReleaseNotice
    {
        private const string ReleasesUrl = "https://api.github.com/repos/EEEureka/SP2-Missile-Optimization/releases?per_page=100&page=";
        internal readonly ReleaseNumber Version;
        private readonly bool _preview;

        private ReleaseNotice(ReleaseNumber version, bool preview)
        {
            Version = version;
            _preview = preview || version.Prerelease;
        }

        internal string Text()
        {
            return $"Missile Optimization v{Version.Label} is available on GitHub."
                + (_preview ? "\nThis is a prerelease. Features may be unstable." : "")
                + "\nYou can turn off plugin update notices in Settings.";
        }

        internal static async Task<ReleaseNotice> CheckAsync(HttpClient client, string installedVersion, CancellationToken cancel)
        {
            ReleaseNumber installed = ReleaseNumber.Parse(installedVersion);
            if (installed == null) return null;
            ReleaseNotice latest = null;
            try
            {
                for (int page = 1; ; page++)
                {
                    using (var response = await client.GetAsync(ReleasesUrl + page, cancel).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) return null;
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        foreach (JObject entry in JArray.Parse(json).OfType<JObject>())
                        {
                            if (entry["draft"]?.Type != JTokenType.Boolean || (bool)entry["draft"] ||
                                entry["prerelease"]?.Type != JTokenType.Boolean || entry["tag_name"]?.Type != JTokenType.String)
                                continue;
                            ReleaseNumber version = ReleaseNumber.Parse((string)entry["tag_name"]);
                            if (version != null && version.CompareTo(latest?.Version ?? installed) > 0)
                                latest = new ReleaseNotice(version, (bool)entry["prerelease"]);
                        }
                        if (!response.Headers.TryGetValues("Link", out var links) ||
                            !links.Any(link => link.Contains("rel=\"next\""))) return latest;
                    }
                }
            }
            catch (Exception)
            {
                // The menu stays usable when the release service or its response is unavailable.
                return null;
            }
        }
    }
}
