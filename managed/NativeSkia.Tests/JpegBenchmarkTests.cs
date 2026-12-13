using System.Diagnostics;
using NUnit.Framework;
using QuestPDF.Skia;

namespace NativeSkia.Tests;

// Times JPEG decoding and encoding, to compare libjpeg-turbo with and without its SIMD code:
// libjpeg-turbo skips the SIMD code when the environment variable JSIMD_FORCENONE=1.
// Explicit: it runs only when selected by name (the Benchmark JPEG SIMD step of the CI workflow).
public class JpegBenchmarkTests
{
    private const int Iterations = 30;

    [Test, Explicit]
    public void DecodeAndEncode()
    {
        var content = File.ReadAllBytes("Input/webpage.jpg");

        // warm-up: loads the native library and selects the SIMD code
        RoundTrip(content);

        var stopwatch = Stopwatch.StartNew();

        for (var i = 0; i < Iterations; i++)
            RoundTrip(content);

        stopwatch.Stop();

        var simd = Environment.GetEnvironmentVariable("JSIMD_FORCENONE") == "1" ? "off" : "on";
        var line = FormattableString.Invariant(
            $"[jpeg-benchmark] SIMD {simd}: {stopwatch.Elapsed.TotalMilliseconds / Iterations:F2} ms per decode + encode of Input/webpage.jpg (average of {Iterations})");

        TestContext.Progress.WriteLine(line);
        File.WriteAllText(Path.Combine(TestFixture.OutputPath, $"jpeg_benchmark_simd_{simd}.txt"), line + Environment.NewLine);
    }

    // full-size decode and JPEG encode (quality 90): the size is not reduced, so nothing is resampled
    private static void RoundTrip(byte[] content)
    {
        using var data = SkData.FromBinary(content);
        using var image = SkImage.FromData(data);
        using var encoded = image.ResizeAndCompress(image.Width, image.Height, 90, false);
        Assert.That(encoded.EncodedDataSize, Is.GreaterThan(0));
    }
}
