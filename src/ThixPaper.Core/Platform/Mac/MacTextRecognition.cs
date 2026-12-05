using System.Runtime.Versioning;
using ThixPaper.Core.Documents;

namespace ThixPaper.Core.Platform.Mac;

/// <summary>
/// The text recognition built into macOS (the Vision framework, <c>VNRecognizeTextRequest</c>, accurate, German and English, with language correction) – no
/// Tesseract needed on a Mac. The picture goes in as PNG; the lines come back in reading order.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacTextRecognition
{
    private static readonly Lazy<bool> Available = new(() =>
    {
        try
        {
            ObjC.LoadFramework("Vision");
            return ObjC.Class("VNRecognizeTextRequest") != IntPtr.Zero && ObjC.Class("VNImageRequestHandler") != IntPtr.Zero;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return false;
        }
    });

    public static bool IsAvailable => Available.Value;

    public static string Recognize(RenderedPage page)
    {
        var png = DocumentReader.EncodePng(page);
        using var pool = ObjC.Pool();
        var options = ObjC.Send(ObjC.Class("NSDictionary"), ObjC.Selector("dictionary"));
        var handler = ObjC.Send(ObjC.Send(ObjC.Class("VNImageRequestHandler"), ObjC.Selector("alloc")), ObjC.Selector("initWithData:options:"), ObjC.Data(png), options);
        var request = ObjC.Send(ObjC.Send(ObjC.Class("VNRecognizeTextRequest"), ObjC.Selector("alloc")), ObjC.Selector("init"));
        try
        {
            ObjC.SendVoidWithInteger(request, ObjC.Selector("setRecognitionLevel:"), 0); // VNRequestTextRecognitionLevelAccurate
            ObjC.SendVoidWithBool(request, ObjC.Selector("setUsesLanguageCorrection:"), true);
            var languages = ObjC.Send(ObjC.Class("NSMutableArray"), ObjC.Selector("array"));
            ObjC.SendVoid(languages, ObjC.Selector("addObject:"), ObjC.String("de-DE"));
            ObjC.SendVoid(languages, ObjC.Selector("addObject:"), ObjC.String("en-US"));
            ObjC.SendVoid(request, ObjC.Selector("setRecognitionLanguages:"), languages);
            var requests = ObjC.Send(ObjC.Class("NSArray"), ObjC.Selector("arrayWithObject:"), request);
            if (!ObjC.SendBool(handler, ObjC.Selector("performRequests:error:"), requests, IntPtr.Zero))
            {
                return "";
            }

            var results = ObjC.Send(request, ObjC.Selector("results"));
            var lines = new List<string>();
            for (var index = 0; index < ObjC.Count(results); index++)
            {
                var candidates = ObjC.SendWithInteger(ObjC.At(results, index), ObjC.Selector("topCandidates:"), 1);
                if (ObjC.Count(candidates) > 0 && ObjC.ToManagedString(ObjC.Send(ObjC.At(candidates, 0), ObjC.Selector("string"))) is { Length: > 0 } line)
                {
                    lines.Add(line);
                }
            }

            return string.Join("\n", lines);
        }
        finally
        {
            ObjC.Send(request, ObjC.Selector("release"));
            ObjC.Send(handler, ObjC.Selector("release"));
        }
    }
}
