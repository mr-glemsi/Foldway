using System.Text.Json.Serialization;
using Foldway.Core.Shell;
using Foldway.Core.Updates;

namespace Foldway.Core.Models;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(EngineManifest))]
[JsonSerializable(typeof(EngineManifestEntry))]
[JsonSerializable(typeof(InstalledEngineMetadata))]
[JsonSerializable(typeof(ShellCacheDocument))]
[JsonSerializable(typeof(ShellTargetEntry))]
[JsonSerializable(typeof(ShellIpcMessage))]
[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(GitHubReleaseAssetDto))]
public sealed partial class CoreJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ShellIpcMessage))]
public sealed partial class CompactJsonContext : JsonSerializerContext;
