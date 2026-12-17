using System.Text.Json;

namespace ContextConvert.Worker;

internal sealed record ConversionJob(string Target, IReadOnlyList<string> Files)
{
    public bool IsCompression => Target.StartsWith("compress", StringComparison.Ordinal);

    private static bool CanCompress(string format, string target) => format switch
    {
        "heic" or "heif" or "bmp" => target == "compress-webp",
        "svg" => target == "compress-svgz",
        "wav" => target == "compress-flac",
        "png" => target is "compress" or "compress-palette",
        _ => target == "compress"
    };

    private static readonly HashSet<string> ImageTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpeg", "png", "webp", "bmp", "tiff"
    };

    private static readonly HashSet<string> VideoTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mov", "webm"
    };

    private static readonly HashSet<string> AudioTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "m4a", "wav", "flac", "ogg"
    };

    public static ConversionJob Load(string path)
    {
        var json = File.ReadAllText(path);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The job file must contain a JSON object.");
        }

        if (!root.TryGetProperty("target", out var targetElement) || targetElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("The job file must include a string target.");
        }

        if (!root.TryGetProperty("files", out var filesElement) || filesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The job file must include a files array.");
        }

        var files = new List<string>();
        foreach (var element in filesElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            {
                throw new InvalidDataException("Every entry in files must be a nonempty path string.");
            }

            files.Add(element.GetString()!);
        }

        return Create(targetElement.GetString()!, files);
    }

    public static ConversionJob Create(string target, IReadOnlyList<string> files)
    {
        var normalizedTarget = target.Trim().TrimStart('.').ToLowerInvariant();
        if (!normalizedTarget.StartsWith("compress", StringComparison.Ordinal) &&
            !ImageTargets.Contains(normalizedTarget) &&
            !VideoTargets.Contains(normalizedTarget) &&
            !AudioTargets.Contains(normalizedTarget))
        {
            throw new InvalidDataException($"Unsupported output format '{target}'.");
        }

        if (files.Count == 0)
        {
            throw new InvalidDataException("Select at least one file to convert.");
        }

        var fullPaths = files.Select(Path.GetFullPath).ToArray();
        if (fullPaths.Any(path => Directory.Exists(path)))
        {
            throw new InvalidDataException("ContextConvert can convert files, not folders.");
        }

        foreach (var path in fullPaths)
        {
            var inputFormat = ConversionFormats.ForInputPath(path);
            if (!CanCompress(inputFormat.CanonicalFormat, normalizedTarget) &&
                !inputFormat.Targets.Contains(normalizedTarget, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"'{Path.GetFileName(path)}' cannot be converted to {normalizedTarget.ToUpperInvariant()}.");
            }

            if (string.Equals(inputFormat.CanonicalFormat, ConversionFormats.CanonicalTarget(normalizedTarget), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"'{Path.GetFileName(path)}' is already in {normalizedTarget.ToUpperInvariant()} format.");
            }
        }

        return new ConversionJob(normalizedTarget, fullPaths);
    }
}
