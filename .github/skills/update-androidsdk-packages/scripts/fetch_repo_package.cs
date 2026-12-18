#!/usr/bin/env dotnet
// Helper for the update-androidsdk-packages skill.
//
// Fetches Google's Android SDK repository manifests and prints the
// <remotePackage>/<localPackage> entries whose `path` contains a given
// substring, sorted by revision (newest first) so the current stable
// release is easy to spot. Also reads legacy <doc> entries as path "docs".
// Read-only research tooling: it never edits repo files.
// Use it to answer "what is the current stable revision/URL/SHA-256
// for package X" before hand-editing Configuration.props / androidsdk.targets /
// AndroidPlatformPackages.props.
//
// Usage:
//   dotnetup dotnet run fetch_repo_package.cs -- --path build-tools
//   dotnetup dotnet run fetch_repo_package.cs -- --path "platforms;android-37" --archives
//   dotnetup dotnet run fetch_repo_package.cs -- --path "extras;android;m2repository" --archives --manifest https://dl.google.com/android/repository/addon2-3.xml
//   dotnetup dotnet run fetch_repo_package.cs -- --path docs --archives --manifest https://dl.google.com/android/repository/repository-12.xml
//   dotnetup dotnet run fetch_repo_package.cs -- --path "system-images;android-29;default;" --archives --manifest https://dl.google.com/android/repository/sys-img/android/sys-img2-3.xml
//
// Notes:
// - Modern Google manifests define <channel id="..."> elements (typically
//   channel-0 = stable, channel-1 = beta, channel-2 = dev, channel-3 = canary).
//   This tool prints both the channel id and its manifest name alongside the
//   revision so the caller can pick the newest channel-0 (stable) release and
//   skip non-zero channels. It flags a package as "preview-looking" when it is
//   on a non-zero channel, its <revision><preview> element is set (nonzero),
//   its <type-details><codename> is non-empty, its <uses-license> ref contains
//   "preview", or its path/display-name/channel name contains an obvious
//   marker (rc, alpha, beta, canary, dev, preview) matched on word boundaries
//   so e.g. "sources" isn't mistaken for "rc". Pass --all to see every match,
//   preview-looking or not. If all matching packages are filtered out as
//   preview-looking, the tool exits 0 with a message instead of treating the
//   family as missing.
// - Only reads data. It does not download archives or compute SHA-256; use
//   sha256_of_url.cs for that once you've picked the exact archive URL
//   (Google's manifests only publish SHA-1).

using System.Text.RegularExpressions;
using System.Xml.Linq;

const string DefaultManifest = "https://dl.google.com/android/repository/repository2-3.xml";
// Word-boundary matches so e.g. "sources;android-35" (contains "rc" inside
// "Sources") isn't mistaken for a release-candidate marker.
var previewMarkers = new Regex(@"\b(rc\d*|alpha\d*|beta\d*|canary|dev\d*|preview)\b", RegexOptions.IgnoreCase);

string? path = null;
string manifest = DefaultManifest;
bool showAll = false;
bool showArchives = false;

for (int i = 0; i < args.Length; i++) {
	switch (args[i]) {
		case "--path": path = ++i < args.Length ? args[i] : null; break;
		case "--manifest": manifest = ++i < args.Length ? args[i] : manifest; break;
		case "--all": showAll = true; break;
		case "--archives": showArchives = true; break;
		case "--help": case "-h":
			PrintUsage();
			return 0;
	}
}

if (string.IsNullOrEmpty(path)) {
	PrintUsage();
	return 1;
}

XDocument doc;
try {
	using var http = new HttpClient();
	http.DefaultRequestHeaders.UserAgent.ParseAdd("dotnet-android-skill/1.0");
	var xml = await http.GetStringAsync(manifest);
	doc = XDocument.Parse(xml);
} catch (Exception ex) {
	Console.Error.WriteLine($"error: failed to fetch/parse {manifest}: {ex.Message}");
	return 1;
}

var channels = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (var ch in doc.Descendants().Where(e => e.Name.LocalName == "channel")) {
	var id = (string?)ch.Attribute("id");
	var name = ch.Value.Trim();
	if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
		channels [id] = name;
}

var matches = new List<PackageMatch>();
int skippedPreviewCount = 0;
foreach (var pkg in doc.Descendants().Where(e => e.Name.LocalName is "remotePackage" or "localPackage" or "doc")) {
	bool legacyDoc = pkg.Name.LocalName == "doc";
	var pkgPath = legacyDoc ? "docs" : (string?)pkg.Attribute("path") ?? "";
	if (!pkgPath.Contains(path, StringComparison.Ordinal))
		continue;

	var revisionElem = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "revision");
	var (revisionText, revisionKey) = ParseRevision(revisionElem);
	bool hasPreviewRevision = revisionElem?.Elements().FirstOrDefault(e => e.Name.LocalName == "preview") is { } previewElem
		&& int.TryParse(previewElem.Value, out var previewNum0) && previewNum0 != 0;
	var displayName = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "display-name")?.Value
		?? (legacyDoc ? "Android SDK Documentation" : "");
	// <channelRef> is a direct child of <remotePackage>/<localPackage>, not of <type-details>.
	var channelRef = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "channelRef")?.Attribute("ref")?.Value ?? "";
	string? channelName = null;
	var channelDisplay = !string.IsNullOrEmpty(channelRef) && channels.TryGetValue(channelRef, out channelName)
		? $"{channelRef} ({channelName})"
		: channelRef;
	bool isNonStableChannel = !string.IsNullOrEmpty(channelRef) && !string.Equals(channelRef, "channel-0", StringComparison.Ordinal);
	bool hasCodename = !string.IsNullOrWhiteSpace(pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "type-details")
		?.Elements().FirstOrDefault(e => e.Name.LocalName == "codename")?.Value);
	var licenseRef = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "uses-license")?.Attribute("ref")?.Value ?? "";
	bool hasPreviewLicense = licenseRef.Contains("preview", StringComparison.OrdinalIgnoreCase);
	bool preview = hasPreviewRevision || hasCodename || hasPreviewLicense || isNonStableChannel || previewMarkers.IsMatch($"{pkgPath} {displayName} {channelName}");
	if (preview && !showAll) {
		skippedPreviewCount++;
		continue;
	}

	var archives = showArchives ? CollectArchives(pkg, manifest) : new List<ArchiveInfo>();
	matches.Add(new PackageMatch(pkgPath, revisionText, revisionKey, displayName, channelDisplay, preview, ParsePlatformKey(pkgPath), archives));
}

if (matches.Count == 0) {
	if (skippedPreviewCount > 0) {
		Console.WriteLine($"No stable packages matched --path '{path}' in {manifest} ({skippedPreviewCount} preview/non-stable package(s) skipped; pass --all to inspect)");
		return 0;
	}
	Console.Error.WriteLine($"No packages matched --path '{path}' in {manifest}");
	return 1;
}

foreach (var m in matches
	.OrderByDescending(m => m.PlatformKey?.Major ?? -1)
	.ThenByDescending(m => m.PlatformKey?.Minor ?? -1)
	.ThenByDescending(m => m.PlatformKey?.Extension ?? -1)
	.ThenByDescending(m => m.RevisionKey)) {
	string flag = m.PreviewGuess ? " [PREVIEW-LOOKING]" : "";
	Console.WriteLine($"{m.Path}  rev={m.Revision}  channel={m.ChannelRef}{flag}  {m.DisplayName}");
	foreach (var a in m.Archives) {
		string tag = string.Join("/", new[] { a.HostOs, a.HostArch }.Where(s => !string.IsNullOrEmpty(s)));
		if (tag.Length == 0)
			tag = "generic";
		Console.WriteLine($"    [{tag}] {a.Url}  sha1={a.Sha1}  size={a.Size}");
	}
}

return 0;

static void PrintUsage()
{
	Console.Error.WriteLine("usage: dotnetup dotnet run fetch_repo_package.cs -- --path <substring> [--manifest <url>] [--all] [--archives]");
	Console.Error.WriteLine($"  --path      required substring to match against each package's `path` attribute (e.g. 'build-tools', 'platforms;android-37', 'emulator')");
	Console.Error.WriteLine($"  --manifest  manifest URL (default: {DefaultManifest}); use addon2-3.xml for extras, repository-12.xml for docs, or a sys-img*.xml URL for system images");
	Console.Error.WriteLine("  --all       show every match, including ones that look like previews (default: stable-looking only)");
	Console.Error.WriteLine("  --archives  print archive URLs + SHA-1 + size for each match (SHA-1 only; recompute SHA-256 from the actual download)");
}

static (string Text, (int, int, int, int) Key) ParseRevision(XElement? revisionElem)
{
	if (revisionElem is null)
		return ("", (0, 0, 0, 0));

	int Int(string name) {
		var s = revisionElem.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
		return int.TryParse(s, out var v) ? v : 0;
	}

	string? Str(string name) => revisionElem.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

	int major = Int("major");
	if (!revisionElem.HasElements)
		int.TryParse(revisionElem.Value, out major);
	string? minor = Str("minor");
	string? micro = Str("micro");
	string? preview = Str("preview");
	int previewNum = int.TryParse(preview, out var p) ? p : 0;
	var parts = new List<string> { major.ToString() };
	if (!string.IsNullOrEmpty(minor)) parts.Add(minor);
	if (!string.IsNullOrEmpty(micro)) parts.Add(micro);
	if (!string.IsNullOrEmpty(preview) && previewNum != 0) parts.Add($"rc{preview}");
	// Sort key includes preview as its own component so e.g. 36.0.0-preview1 and
	// 36.0.0-preview2 don't collapse to the same key, and so a stable release
	// (previewNum == 0) always sorts *after* any preview of the same
	// major.minor.micro (Google publishes previews before promoting to stable).
	return (string.Join(".", parts), (major, Int("minor"), Int("micro"), previewNum == 0 ? int.MaxValue : previewNum));
}

static List<ArchiveInfo> CollectArchives(XElement pkg, string manifestUrl)
{
	var result = new List<ArchiveInfo>();
	Uri? baseUri = Uri.TryCreate(manifestUrl, UriKind.Absolute, out var u) ? u : null;
	foreach (var archivesElem in pkg.Elements().Where(e => e.Name.LocalName == "archives")) {
		foreach (var archive in archivesElem.Elements().Where(e => e.Name.LocalName == "archive")) {
			var complete = pkg.Name.LocalName == "doc"
				? archive
				: archive.Elements().FirstOrDefault(e => e.Name.LocalName == "complete");
			if (complete is null)
				continue;
			string hostOs = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "host-os")?.Value ?? "";
			string hostArch = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "host-arch")?.Value ?? "";
			string rawUrl = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "url")?.Value ?? "";
			// Archive <url> values in the manifest are relative to the manifest's own
			// location (e.g. "build-tools_r30.0.3-linux.zip"), not absolute. Resolve
			// against the manifest URI so the printed URL can be fed straight into
			// sha256_of_url.cs / DownloadFile without the caller having to guess the
			// base path.
			string url = rawUrl;
			if (baseUri is not null && Uri.TryCreate(baseUri, rawUrl, out var resolved))
				url = resolved.AbsoluteUri;
			string sha1 = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "checksum")?.Value ?? "";
			string size = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "size")?.Value ?? "";
			result.Add(new ArchiveInfo(hostOs, hostArch, url, sha1, size));
		}
	}
	return result;
}

static (int Major, int Minor, int Extension)? ParsePlatformKey(string path)
{
	var match = Regex.Match(path, @"(?:^|;)android-(\d+)(?:\.(\d+))?(?:-ext(\d+))?(?:$|;)", RegexOptions.IgnoreCase);
	if (!match.Success || !int.TryParse(match.Groups [1].Value, out var major))
		return null;
	int.TryParse(match.Groups [2].Value, out var minor);
	int.TryParse(match.Groups [3].Value, out var extension);
	return (major, minor, extension);
}

record PackageMatch(string Path, string Revision, (int, int, int, int) RevisionKey, string DisplayName, string ChannelRef, bool PreviewGuess, (int Major, int Minor, int Extension)? PlatformKey, List<ArchiveInfo> Archives);
record ArchiveInfo(string HostOs, string HostArch, string Url, string Sha1, string Size);
