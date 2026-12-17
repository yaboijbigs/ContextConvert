using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextConvert.Worker;

internal sealed record ConversionUpdate(int Index, int Total, string FileName, double? Fraction, bool IsComplete = false);
internal sealed record ConversionFailure(string FileName, string Message);
internal sealed record ConversionRunResult(IReadOnlyList<string> Outputs, IReadOnlyList<ConversionFailure> Failures, bool WasCanceled);

internal sealed class ConversionEngine
{
    private readonly string _applicationDirectory;

    public ConversionEngine(string? applicationDirectory = null)
    {
        _applicationDirectory = Path.GetFullPath(applicationDirectory ?? AppContext.BaseDirectory);
    }

    public async Task<ConversionRunResult> RunAsync(
        ConversionJob job,
        IProgress<ConversionUpdate>? progress,
        CancellationToken cancellationToken,
        bool recycleOriginals = false)
    {
        var outputs = new List<string>();
        var failures = new List<ConversionFailure>();
        var imageTool = job.Target is "jpeg" or "png" or "webp" or "bmp" or "tiff"
            ? RequireTool(Path.Combine("tools", "image", "magick.exe"), "ImageMagick")
            : null;
        var ffmpeg = job.Target is "mp4" or "mov" or "webm" or "mp3" or "m4a" or "wav" or "flac" or "ogg"
            ? RequireTool(Path.Combine("tools", "media", "ffmpeg.exe"), "FFmpeg")
            : null;
        var ffprobe = ffmpeg is null ? null : RequireTool(Path.Combine("tools", "media", "ffprobe.exe"), "FFprobe");

        for (var index = 0; index < job.Files.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ConversionRunResult(outputs, failures, true);
            }
            var inputPath = job.Files[index];
            var fileName = Path.GetFileName(inputPath);
            progress?.Report(new ConversionUpdate(index, job.Files.Count, fileName, null));

            try
            {
                if (!File.Exists(inputPath))
                {
                    throw new FileNotFoundException("The selected file no longer exists.", inputPath);
                }

                cancellationToken.ThrowIfCancellationRequested();
                var recycle = recycleOriginals &&
                    !(ConversionFormats.ForInputPath(inputPath).IsVideo &&
                      job.Target is "mp3" or "m4a" or "wav" or "flac" or "ogg");
                // Keep the selected file from being replaced during a long conversion.
                using var source = recycle ? File.OpenRead(inputPath) : null;
                var outputPath = imageTool is not null
                    ? await ConvertImageAsync(imageTool, inputPath, job.Target, cancellationToken)
                    : await ConvertMediaAsync(ffmpeg!, ffprobe!, inputPath, job.Target, cancellationToken, fraction =>
                        progress?.Report(new ConversionUpdate(index, job.Files.Count, fileName, fraction)));
                outputs.Add(outputPath);
                if (source != null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    source.Dispose();
                    try
                    {
                        OriginalFiles.Recycle(inputPath);
                    }
                    catch (Exception ex)
                    {
                        failures.Add(new ConversionFailure(fileName, $"Output saved. Could not recycle the original. {ex.Message}"));
                    }
                }
                progress?.Report(new ConversionUpdate(index, job.Files.Count, fileName, 1, IsComplete: true));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ConversionRunResult(outputs, failures, true);
            }
            catch (Exception exception)
            {
                failures.Add(new ConversionFailure(fileName, exception.Message));
                progress?.Report(new ConversionUpdate(index, job.Files.Count, fileName, 1, IsComplete: true));
            }
        }

        return new ConversionRunResult(outputs, failures, false);
    }

    private string RequireTool(string relativePath, string displayName)
    {
        var path = Path.Combine(_applicationDirectory, relativePath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"{displayName} is missing from the ContextConvert installation. Expected to find {relativePath.Replace(Path.DirectorySeparatorChar, '/')} next to ContextConvert.exe.",
                path);
        }

        return path;
    }

    private static async Task<string> ConvertImageAsync(
        string imageMagickPath,
        string inputPath,
        string target,
        CancellationToken cancellationToken)
    {
        var temporaryPath = CreateTemporaryPath(Path.GetDirectoryName(inputPath)!);
        try
        {
            var startInfo = CreateStartInfo(imageMagickPath);
            var inputFormat = ConversionFormats.ImageMagickInputFormat(inputPath);
            string? svg = null;
            if (inputFormat == "HEIC")
            {
                startInfo.ArgumentList.Add("-define");
                startInfo.ArgumentList.Add("heic:primary-image=true");
            }

            if (inputFormat == "RSVG")
            {
                svg = await SvgInput.ReadAsync(inputPath, cancellationToken);
                startInfo.ArgumentList.Add("-background");
                startInfo.ArgumentList.Add("none");
                startInfo.ArgumentList.Add("-density");
                startInfo.ArgumentList.Add("96");
                startInfo.ArgumentList.Add("RSVG:-");
            }
            else
            {
                startInfo.ArgumentList.Add($"{inputFormat}:{inputPath}[0]");
            }
            startInfo.ArgumentList.Add("-auto-orient");

            if (target == "jpeg")
            {
                startInfo.ArgumentList.Add("-background");
                startInfo.ArgumentList.Add("white");
                startInfo.ArgumentList.Add("-alpha");
                startInfo.ArgumentList.Add("remove");
                startInfo.ArgumentList.Add("-alpha");
                startInfo.ArgumentList.Add("off");
                startInfo.ArgumentList.Add("-quality");
                startInfo.ArgumentList.Add("92");
            }
            else if (target == "png" && inputFormat == "HEIC")
            {
                // PNG compression level 1, adaptive filtering. Pixel data stays lossless.
                startInfo.ArgumentList.Add("-quality");
                startInfo.ArgumentList.Add("15");
            }
            else if (target == "webp")
            {
                startInfo.ArgumentList.Add("-quality");
                startInfo.ArgumentList.Add("90");
            }

            var format = ConversionFormats.ImageMagickFormat(target);
            startInfo.ArgumentList.Add($"{format}:{temporaryPath}");

            var result = await RunProcessAsync(startInfo, null, cancellationToken, svg);
            EnsureProcessSucceeded("ImageMagick", result);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureOutputCreated(temporaryPath);
            return CommitTemporaryOutput(temporaryPath, inputPath, target);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static async Task<string> ConvertMediaAsync(
        string ffmpegPath,
        string ffprobePath,
        string inputPath,
        string target,
        CancellationToken cancellationToken,
        Action<double> reportProgress)
    {
        var probe = await ProbeMediaAsync(ffprobePath, inputPath, cancellationToken);
        var outputIsAudio = target is "mp3" or "m4a" or "wav" or "flac" or "ogg";
        ProbeStream? outputVideo = null;
        IReadOnlyList<ProbeStream> outputAudioStreams;

        if (outputIsAudio)
        {
            var defaultAudio = probe.Streams.FirstOrDefault(stream => stream.CodecType == "audio" && stream.IsDefault);
            var firstAudio = probe.Streams.FirstOrDefault(stream => stream.CodecType == "audio");
            var selectedAudio = defaultAudio ?? firstAudio;
            if (selectedAudio is null)
            {
                throw new InvalidDataException("This file does not contain an audio track to convert.");
            }

            outputAudioStreams = [selectedAudio];
        }
        else
        {
            outputVideo = probe.Streams.FirstOrDefault(stream => stream.CodecType == "video" && !stream.IsAttachedPicture);
            if (outputVideo is null)
            {
                throw new InvalidDataException("This file does not contain a video track to convert.");
            }

            outputAudioStreams = probe.Streams.Where(stream => stream.CodecType == "audio").ToArray();
        }

        var temporaryPath = CreateTemporaryPath(Path.GetDirectoryName(inputPath)!);
        try
        {
            var startInfo = CreateStartInfo(ffmpegPath);
            var args = startInfo.ArgumentList;
            args.Add("-hide_banner");
            args.Add("-nostdin");
            args.Add("-y");
            args.Add("-v");
            args.Add("error");
            args.Add("-xerror");
            args.Add("-progress");
            args.Add("pipe:1");
            args.Add("-nostats");
            args.Add("-protocol_whitelist");
            args.Add("file");
            args.Add("-f");
            args.Add(ConversionFormats.FfmpegDemuxer(inputPath));
            args.Add("-i");
            args.Add(inputPath);

            if (outputIsAudio)
            {
                args.Add("-map");
                args.Add($"0:{outputAudioStreams[0].Index}");
                args.Add("-vn");
                args.Add("-sn");
                args.Add("-dn");
                AddAudioEncoding(args, target);
            }
            else
            {
                args.Add("-map");
                args.Add($"0:{outputVideo!.Index}");
                foreach (var audioStream in outputAudioStreams)
                {
                    args.Add("-map");
                    args.Add($"0:{audioStream.Index}");
                }

                args.Add("-sn");
                args.Add("-dn");
                AddVideoEncoding(args, target, outputVideo!, outputAudioStreams);
            }

            if (probe.Duration is { } duration && duration > TimeSpan.Zero)
            {
                args.Add("-f");
                args.Add(ConversionFormats.FfmpegMuxer(target));
                args.Add(temporaryPath);

                var result = await RunProcessAsync(startInfo, outTime => reportProgress(Math.Clamp(outTime.TotalSeconds / duration.TotalSeconds, 0, 0.99)), cancellationToken);
                EnsureProcessSucceeded("FFmpeg", result);
            }
            else
            {
                args.Add("-f");
                args.Add(ConversionFormats.FfmpegMuxer(target));
                args.Add(temporaryPath);

                var result = await RunProcessAsync(startInfo, null, cancellationToken);
                EnsureProcessSucceeded("FFmpeg", result);
            }

            cancellationToken.ThrowIfCancellationRequested();
            EnsureOutputCreated(temporaryPath);
            return CommitTemporaryOutput(temporaryPath, inputPath, target);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void AddVideoEncoding(
        ICollection<string> arguments,
        string target,
        ProbeStream video,
        IReadOnlyList<ProbeStream> audioStreams)
    {
        var supportsH264Copy = target is "mp4" or "mov";
        var supportsWebmVideoCopy = target == "webm" && (video.CodecName is "vp8" or "vp9" or "av1");
        if ((supportsH264Copy && video.CodecName == "h264") || supportsWebmVideoCopy)
        {
            arguments.Add("-c:v");
            arguments.Add("copy");
        }
        else if (target == "webm")
        {
            arguments.Add("-c:v");
            arguments.Add("libvpx-vp9");
            arguments.Add("-crf");
            arguments.Add("32");
            arguments.Add("-b:v");
            arguments.Add("0");
            arguments.Add("-pix_fmt");
            arguments.Add("yuv420p");
        }
        else
        {
            arguments.Add("-c:v");
            arguments.Add("libx264");
            arguments.Add("-preset");
            arguments.Add("medium");
            arguments.Add("-crf");
            arguments.Add("23");
            arguments.Add("-pix_fmt");
            arguments.Add("yuv420p");
        }

        for (var streamIndex = 0; streamIndex < audioStreams.Count; streamIndex++)
        {
            var audio = audioStreams[streamIndex];
            var supportsAacCopy = (target is "mp4" or "mov") && audio.CodecName == "aac";
            var supportsWebmAudioCopy = target == "webm" && (audio.CodecName is "opus" or "vorbis");
            AddArgument(arguments, "-c:a:{0}", streamIndex);
            if (supportsAacCopy || supportsWebmAudioCopy)
            {
                arguments.Add("copy");
            }
            else if (target == "webm")
            {
                arguments.Add("libopus");
                AddArgument(arguments, "-b:a:{0}", streamIndex);
                arguments.Add("160k");
            }
            else
            {
                arguments.Add("aac");
                AddArgument(arguments, "-b:a:{0}", streamIndex);
                arguments.Add("192k");
            }

            if (audio.IsDefault)
            {
                AddArgument(arguments, "-disposition:a:{0}", streamIndex);
                arguments.Add("default");
            }
            else
            {
                AddArgument(arguments, "-disposition:a:{0}", streamIndex);
                arguments.Add("0");
            }
        }

        if (target is "mp4" or "m4a")
        {
            arguments.Add("-movflags");
            arguments.Add("+faststart");
        }
    }

    private static void AddAudioEncoding(ICollection<string> arguments, string target)
    {
        arguments.Add("-c:a");
        switch (target)
        {
            case "mp3":
                arguments.Add("libmp3lame");
                arguments.Add("-q:a");
                arguments.Add("2");
                break;
            case "m4a":
                arguments.Add("aac");
                arguments.Add("-b:a");
                arguments.Add("192k");
                arguments.Add("-movflags");
                arguments.Add("+faststart");
                break;
            case "wav":
                arguments.Add("pcm_s16le");
                break;
            case "flac":
                arguments.Add("flac");
                break;
            case "ogg":
                arguments.Add("libvorbis");
                arguments.Add("-q:a");
                arguments.Add("5");
                break;
            default:
                throw new InvalidDataException($"Unsupported audio output format '{target}'.");
        }
    }

    private static void AddArgument(ICollection<string> arguments, string format, int streamIndex)
    {
        arguments.Add(string.Format(CultureInfo.InvariantCulture, format, streamIndex));
    }

    private static async Task<MediaProbe> ProbeMediaAsync(string ffprobePath, string inputPath, CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(ffprobePath);
        var args = startInfo.ArgumentList;
        args.Add("-hide_banner");
        args.Add("-v");
        args.Add("error");
        args.Add("-show_entries");
        args.Add("stream=index,codec_name,codec_type:stream_disposition=attached_pic,default:format=duration");
        args.Add("-of");
        args.Add("json");
        args.Add("-protocol_whitelist");
        args.Add("file");
        args.Add("-f");
        args.Add(ConversionFormats.FfmpegDemuxer(inputPath));
        args.Add(inputPath);

        var processOutput = await RunProcessWithOutputAsync(startInfo, cancellationToken);
        if (processOutput.ExitCode != 0)
        {
            throw new InvalidDataException(FormatToolError("FFprobe", processOutput.ExitCode, processOutput.StandardError));
        }

        using var document = JsonDocument.Parse(processOutput.StandardOutput);
        var streams = new List<ProbeStream>();
        if (document.RootElement.TryGetProperty("streams", out var streamsElement))
        {
            foreach (var streamElement in streamsElement.EnumerateArray())
            {
                var index = streamElement.GetProperty("index").GetInt32();
                var codecType = streamElement.TryGetProperty("codec_type", out var typeElement) ? typeElement.GetString() ?? "" : "";
                var codecName = streamElement.TryGetProperty("codec_name", out var codecElement) ? codecElement.GetString() ?? "" : "";
                var attachedPicture = streamElement.TryGetProperty("disposition", out var dispositionElement) &&
                    dispositionElement.TryGetProperty("attached_pic", out var attachedElement) &&
                    attachedElement.ValueKind == JsonValueKind.Number && attachedElement.GetInt32() != 0;
                var isDefault = streamElement.TryGetProperty("disposition", out dispositionElement) &&
                    dispositionElement.TryGetProperty("default", out var defaultElement) &&
                    defaultElement.ValueKind == JsonValueKind.Number && defaultElement.GetInt32() != 0;
                streams.Add(new ProbeStream(index, codecName, codecType, attachedPicture, isDefault));
            }
        }

        TimeSpan? duration = null;
        if (document.RootElement.TryGetProperty("format", out var formatElement) &&
            formatElement.TryGetProperty("duration", out var durationElement) &&
            double.TryParse(durationElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
            seconds > 0)
        {
            duration = TimeSpan.FromSeconds(seconds);
        }

        return new MediaProbe(streams, duration);
    }

    private static async Task<ProcessResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        Action<TimeSpan>? progress,
        CancellationToken cancellationToken,
        string? standardInput = null)
    {
        if (standardInput is not null)
        {
            startInfo.RedirectStandardInput = true;
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
        }
        var process = StartProcess(startInfo);
        using (process)
        using (cancellationToken.Register(static state => KillProcess((Process)state!), process))
        {
            var standardErrorTask = process.StandardError.ReadToEndAsync();
            var standardOutputTask = progress is null
                ? process.StandardOutput.ReadToEndAsync()
                : ReadProgressAsync(process.StandardOutput, progress);

            if (standardInput is not null)
            {
                try
                {
                    await using var writer = process.StandardInput;
                    await writer.WriteAsync(standardInput.AsMemory(), cancellationToken);
                }
                catch (Exception)
                {
                    KillProcess(process);
                    await process.WaitForExitAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
            }

            await process.WaitForExitAsync();
            var standardError = await standardErrorTask;
            var standardOutput = await standardOutputTask;
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessResult(process.ExitCode, standardOutput, standardError);
        }
    }

    private static async Task<ProcessResult> RunProcessWithOutputAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        var process = StartProcess(startInfo);
        using (process)
        using (cancellationToken.Register(static state => KillProcess((Process)state!), process))
        {
            var standardErrorTask = process.StandardError.ReadToEndAsync();
            var standardOutputTask = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var standardError = await standardErrorTask;
            var standardOutput = await standardOutputTask;
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessResult(process.ExitCode, standardOutput, standardError);
        }
    }

    private static Process StartProcess(ProcessStartInfo startInfo)
    {
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Could not start {Path.GetFileName(startInfo.FileName)}.");
        }

        return process;
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static async Task<string> ReadProgressAsync(StreamReader reader, Action<TimeSpan> progress)
    {
        var latestOutputTime = TimeSpan.Zero;
        while (await reader.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("out_time=", StringComparison.Ordinal) ||
                !TimeSpan.TryParse(line[9..], CultureInfo.InvariantCulture, out var outputTime))
            {
                continue;
            }

            latestOutputTime = outputTime;
            progress(outputTime);
        }

        return latestOutputTime.ToString("c", CultureInfo.InvariantCulture);
    }

    private static ProcessStartInfo CreateStartInfo(string executablePath)
    {
        return new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }

    private static string CreateTemporaryPath(string directory)
    {
        var path = Path.Combine(directory, $".contextconvert-{Guid.NewGuid():N}.partial");
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
        }

        return path;
    }

    private static string CommitTemporaryOutput(string temporaryPath, string inputPath, string target)
    {
        var directory = Path.GetDirectoryName(inputPath)!;
        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "Converted file";
        }

        var extension = ConversionFormats.OutputExtension(target);
        for (var suffix = 0; ; suffix++)
        {
            var outputName = suffix == 0 ? $"{baseName}{extension}" : $"{baseName} ({suffix}){extension}";
            var outputPath = Path.Combine(directory, outputName);
            try
            {
                File.Move(temporaryPath, outputPath, overwrite: false);
                return outputPath;
            }
            catch (IOException) when (File.Exists(outputPath))
            {
            }
        }
    }

    private static void EnsureProcessSucceeded(string toolName, ProcessResult result)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidDataException(FormatToolError(toolName, result.ExitCode, result.StandardError));
        }
    }

    private static void EnsureOutputCreated(string temporaryPath)
    {
        var info = new FileInfo(temporaryPath);
        if (!info.Exists || info.Length == 0)
        {
            throw new InvalidDataException("The conversion tool finished without creating a usable output file.");
        }
    }

    private static string FormatToolError(string toolName, int exitCode, string error)
    {
        var detail = string.IsNullOrWhiteSpace(error) ? "No details were reported." : error.Trim();
        if (detail.Length > 1500)
        {
            detail = detail[^1500..];
        }

        return $"{toolName} exited with code {exitCode}. {detail}";
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record ProbeStream(int Index, string CodecName, string CodecType, bool IsAttachedPicture, bool IsDefault);
    private sealed record MediaProbe(IReadOnlyList<ProbeStream> Streams, TimeSpan? Duration);
    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
