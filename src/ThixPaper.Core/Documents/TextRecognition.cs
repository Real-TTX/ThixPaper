using System.Diagnostics;
using System.Runtime.Versioning;
using ThixPaper.Core.Infrastructure;

namespace ThixPaper.Core.Documents;

/// <summary>
/// The text recognition (OCR) of scans and pictures, on this computer only: on Windows the recognition built into Windows (<c>Windows.Media.Ocr</c>, the languages
/// of the user profile – German needs the German language pack), on macOS the one built into macOS (Vision, <see cref="Platform.Mac.MacTextRecognition"/>);
/// else – or when the system has none – Tesseract when it is installed (<c>tesseract</c> on the PATH or from Homebrew, languages <c>deu+eng</c>). Without any
/// a scan keeps no text (its title and metadata are still searched).
/// </summary>
public static class TextRecognition
{
    private static readonly Lazy<string?> TesseractPath = new(FindTesseract);

    /// <summary>Tests switch the recognition off (and the self test asks what is there).</summary>
    internal static bool IsDisabledForTests { get; set; }

    public static bool IsAvailable => !IsDisabledForTests && (HasWindowsOcr || HasMacOcr || TesseractPath.Value is not null);

    /// <summary>The recognition that runs, in words (settings page).</summary>
    public static string Description => IsDisabledForTests ? "aus"
        : HasWindowsOcr ? "Windows-Texterkennung"
        : HasMacOcr ? "macOS-Texterkennung (Vision)"
        : TesseractPath.Value is { } path ? $"Tesseract ({path})"
        : "keine (Tesseract installieren)";

    private static bool HasWindowsOcr => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) && WindowsOcr.IsAvailable;

    private static bool HasMacOcr => OperatingSystem.IsMacOSVersionAtLeast(10, 15) && Platform.Mac.MacTextRecognition.IsAvailable;

    /// <summary>The text of a page (empty when nothing could be recognised).</summary>
    public static async Task<string> RecognizeAsync(RenderedPage page, CancellationToken cancellationToken)
    {
        if (IsDisabledForTests)
        {
            return "";
        }

        try
        {
            if (HasWindowsOcr && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
            {
                return await WindowsOcr.RecognizeAsync(page, cancellationToken);
            }

            if (HasMacOcr && OperatingSystem.IsMacOSVersionAtLeast(10, 15))
            {
                return await Task.Run(() => OperatingSystem.IsMacOS() ? Platform.Mac.MacTextRecognition.Recognize(page) : "", cancellationToken);
            }

            if (TesseractPath.Value is { } tesseract)
            {
                return await RunTesseractAsync(tesseract, page, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Warning($"Text recognition failed: {exception.GetType().Name}: {exception.Message}");
        }

        return "";
    }

    private static async Task<string> RunTesseractAsync(string tesseract, RenderedPage page, CancellationToken cancellationToken)
    {
        var picture = Path.Combine(Path.GetTempPath(), $"thixpaper-ocr-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(picture, DocumentReader.EncodePng(page), cancellationToken);
            var start = new ProcessStartInfo(tesseract) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in new[] { picture, "-", "-l", "deu+eng" })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start) ?? throw new InvalidOperationException("tesseract did not start");
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            _ = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (await output).Trim();
        }
        finally
        {
            try
            {
                File.Delete(picture);
            }
            catch (IOException)
            {
                // the temp folder is cleaned by the system
            }
        }
    }

    private static string? FindTesseract()
    {
        var name = OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract";
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name))
            .Concat(["/opt/homebrew/bin/tesseract", "/usr/local/bin/tesseract", @"C:\Program Files\Tesseract-OCR\tesseract.exe"]);
        return candidates.FirstOrDefault(File.Exists);
    }
}

/// <summary>The recognition built into Windows 10/11.</summary>
[SupportedOSPlatform("windows10.0.10240")]
internal static class WindowsOcr
{
    private static readonly Lazy<bool> Available = new(() =>
    {
#if WINDOWS
        try
        {
            return Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages() is not null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
#else
        return false;
#endif
    });

    public static bool IsAvailable => Available.Value;

    public static async Task<string> RecognizeAsync(RenderedPage page, CancellationToken cancellationToken)
    {
#if WINDOWS
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
        {
            return "";
        }

        // Windows reads pictures up to OcrEngine.MaxImageDimension (10000) pixels
        var buffer = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(page.Bgra);
        using var bitmap = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(buffer, Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, page.Width,
            page.Height, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken);
        return string.Join("\n", result.Lines.Select(line => line.Text));
#else
        await Task.CompletedTask;
        return "";
#endif
    }
}
