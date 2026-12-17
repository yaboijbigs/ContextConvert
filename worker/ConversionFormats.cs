namespace ContextConvert.Worker;

internal sealed record InputFormat(string CanonicalFormat, IReadOnlyList<string> Targets, bool IsImage, bool IsVideo, bool IsAudio);

internal static class ConversionFormats
{
    private static readonly string[] ImageTargets = ["jpeg", "png", "webp", "bmp", "tiff"];
    private static readonly string[] VideoTargets = ["mp4", "mov", "webm", "mp3", "m4a", "wav", "flac", "ogg"];
    private static readonly string[] AudioTargets = ["mp3", "m4a", "wav", "flac", "ogg"];

    public static InputFormat ForInputPath(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "heic" or "heif" or "svg" => new InputFormat(extension, ImageTargets, true, false, false),
            "jpeg" or "jpg" => new InputFormat("jpeg", ImageTargets, true, false, false),
            "png" => new InputFormat("png", ImageTargets, true, false, false),
            "webp" => new InputFormat("webp", ImageTargets, true, false, false),
            "bmp" => new InputFormat("bmp", ImageTargets, true, false, false),
            "tif" or "tiff" => new InputFormat("tiff", ImageTargets, true, false, false),
            "mov" or "mp4" or "mkv" or "avi" or "webm" => new InputFormat(extension, VideoTargets, false, true, false),
            "mp3" or "m4a" or "aac" or "wav" or "flac" or "ogg" => new InputFormat(extension, AudioTargets, false, false, true),
            _ => throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image, video, or audio file.")
        };
    }

    public static string CanonicalTarget(string target) => target.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => "jpeg",
        "tif" or "tiff" => "tiff",
        _ => target.ToLowerInvariant()
    };

    public static string OutputExtension(string target) => target.ToLowerInvariant() switch
    {
        "jpeg" => ".jpeg",
        "png" => ".png",
        "webp" => ".webp",
        "bmp" => ".bmp",
        "tiff" => ".tiff",
        "mp4" => ".mp4",
        "mov" => ".mov",
        "webm" => ".webm",
        "mp3" => ".mp3",
        "m4a" => ".m4a",
        "wav" => ".wav",
        "flac" => ".flac",
        "ogg" => ".ogg",
        _ => throw new InvalidDataException($"Unsupported output format '{target}'.")
    };

    public static string ImageMagickFormat(string target) => target.ToLowerInvariant() switch
    {
        "jpeg" => "JPEG",
        "png" => "PNG",
        "webp" => "WEBP",
        "bmp" => "BMP",
        "tiff" => "TIFF",
        _ => throw new InvalidDataException($"'{target}' is not an image output format.")
    };

    public static string ImageMagickInputFormat(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".heic" or ".heif" => "HEIC",
        ".svg" => "RSVG",
        ".jpg" or ".jpeg" => "JPEG",
        ".png" => "PNG",
        ".webp" => "WEBP",
        ".bmp" => "BMP",
        ".tif" or ".tiff" => "TIFF",
        _ => throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image file.")
    };

    public static string FfmpegDemuxer(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mov" or ".mp4" or ".m4a" => "mov",
        ".mkv" or ".webm" => "matroska",
        ".avi" => "avi",
        ".mp3" => "mp3",
        ".aac" => "aac",
        ".wav" => "wav",
        ".flac" => "flac",
        ".ogg" => "ogg",
        _ => throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported audio or video file.")
    };

    public static string FfmpegMuxer(string target) => target.ToLowerInvariant() switch
    {
        "mkv" => "matroska",
        "avi" => "avi",
        "aac" => "adts",
        "mp4" or "m4a" => "mp4",
        "mov" => "mov",
        "webm" => "webm",
        "mp3" => "mp3",
        "wav" => "wav",
        "flac" => "flac",
        "ogg" => "ogg",
        _ => throw new InvalidDataException($"'{target}' is not a media output format.")
    };
}
