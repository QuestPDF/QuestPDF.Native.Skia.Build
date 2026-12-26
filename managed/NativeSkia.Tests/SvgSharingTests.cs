using NUnit.Framework;
using QuestPDF.Skia;
using QuestPDF.Skia.Text;

namespace NativeSkia.Tests;

public class SvgSharingTests
{
    // Gradients, patterns and other references used to be removed from the shared SVG object while they were drawn.
    // Other threads did not find them, and the output was incomplete or the process crashed.
    [Test]
    public void SharedSvgCanBeDrawnByManyThreads()
    {
        var elements = string.Concat(Enumerable.Range(0, 20).Select(x =>
            $"""<rect x="{x}" width="50%" height="50%" fill="url(#gradient)" /><use href="#shape" />"""));

        using var svg = LoadSvg(
            $"""
             <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%">
                 <linearGradient id="gradient"><stop offset="0" stop-color="red" /><stop offset="1" stop-color="blue" /></linearGradient>
                 <g id="shape"><rect width="10" height="10" fill="green" /></g>
                 {elements}
             </svg>
             """);

        // the SVG has a relative size, so the result depends on the size of the drawing area
        var expected = new[] { 100, 200 }.ToDictionary(x => x, x => Draw(svg, x));
        Assert.That(expected[100], Is.Not.EqualTo(expected[200]));

        var differences = 0;

        Parallel.For(0, 1_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
        {
            var size = index % 2 == 0 ? 100 : 200;

            if (!Draw(svg, size).AsSpan().SequenceEqual(expected[size]))
                Interlocked.Increment(ref differences);
        });

        Assert.That(differences, Is.Zero);
    }

    [Test]
    public void DeeplyNestedSvg_IsRefused()
    {
        Assert.DoesNotThrow(new Action(() => LoadSvg(CreateNestedSvg(200)).Dispose()));

        // used to crash the process
        var exception = Assert.Throws<Exception>(new Action(() => LoadSvg(CreateNestedSvg(100_000))));
        Assert.That(exception.Message, Is.EqualTo("Cannot decode the provided SVG image."));

        static string CreateNestedSvg(int depth)
        {
            var start = string.Concat(Enumerable.Repeat("<g>", depth));
            var end = string.Concat(Enumerable.Repeat("</g>", depth));
            return $"""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100">{start}<rect width="10" height="10" />{end}</svg>""";
        }
    }

    [Test]
    public void LongChainOfReferences_DoesNotCrash()
    {
        var elements = string.Concat(Enumerable.Range(0, 20_000).Select(x => $"""<g id="g{x}"><use href="#g{x + 1}" /></g>"""));
        using var svg = LoadSvg($"""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><defs>{elements}</defs><use href="#g0" /></svg>""");

        Assert.That(Draw(svg, 100), Is.Not.Empty);
    }

    private static SkSvgImage LoadSvg(string content)
    {
        using var typefaceProvider = new SkTypefaceProvider();
        return new SkSvgImage(content, SkResourceProvider.Local, typefaceProvider, SkFontManager.Global);
    }

    private static byte[] Draw(SkSvgImage svg, int size)
    {
        using var bitmap = new SkBitmap(size, size);

        using (var canvas = SkCanvas.CreateFromBitmap(bitmap))
            canvas.DrawSvg(svg, size, size);

        using var data = bitmap.EncodeAsPng();
        return data.ToBytes();
    }
}
