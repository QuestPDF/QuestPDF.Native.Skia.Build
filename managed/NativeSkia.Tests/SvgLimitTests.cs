using NUnit.Framework;
using QuestPDF.Skia;
using QuestPDF.Skia.Text;

namespace NativeSkia.Tests;

/// <summary>
/// A small SVG file from an untrusted source can describe a drawing that needs hours, gigabytes of memory, or crashes the process.
/// Such files are refused, and other files are not affected.
/// </summary>
public class SvgLimitTests
{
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

    private static IEnumerable<TestCaseData> TooComplexSvgs()
    {
        yield return Create("LongChainOfReferences",
            string.Concat(Enumerable.Range(0, 20_000).Select(x => $"""<g id="g{x}"><use href="#g{x + 1}" /></g>""")));

        yield return Create("MultipliedReferences",
            string.Concat(Enumerable.Range(0, 12).Select(x => $"""<g id="g{x}">{Repeat($"""<use href="#g{x + 1}" />""", 10)}</g>""")) +
            """<rect id="g12" width="10" height="10" />""");

        yield return Create("MultipliedEffects",
            "<filter id=\"filter\">" +
            string.Concat(Enumerable.Range(0, 60).Select(x => $"""<feBlend in="r{x}" in2="r{x}" result="r{x + 1}" />""")) +
            """</filter><rect width="100" height="100" filter="url(#filter)" />""");

        yield return Create("ManyDashes",
            """<path d="M0 0H100" stroke="red" stroke-dasharray="0.00001" />""");

        yield return Create("ManyDashesInText",
            """<text y="50" font-family="Noto Sans" stroke="red" stroke-dasharray="0.00001">text</text>""");

        yield return Create("NestedLayers",
            Repeat("""<g opacity="0.9">""", 100) + """<rect width="100" height="100" />""" + Repeat("</g>", 100));

        static TestCaseData Create(string name, string content) => new TestCaseData(content).SetArgDisplayNames(name);
    }

    [TestCaseSource(nameof(TooComplexSvgs))]
    [CancelAfter(30_000)]
    public void TooComplexSvg_IsRefused(string content)
    {
        using var svg = LoadSvg(content);
        var exception = Assert.Throws<Exception>(new Action(() => Draw(svg)));
        Assert.That(exception.Message, Is.EqualTo("The provided SVG image is too complex to be drawn."));

        // the same thread can continue to draw other images
        using var simpleSvg = LoadSvg("""<rect width="100" height="100" />""");
        Assert.DoesNotThrow(new Action(() => Draw(simpleSvg)));
    }

    // used to never finish
    [Test]
    public void LoopOfPatternReferences_IsDrawn()
    {
        using var svg = LoadSvg("""<pattern id="a" href="#a" /><rect width="100" height="100" fill="url(#a)" />""");
        Assert.DoesNotThrow(new Action(() => Draw(svg)));
    }

    [Test]
    public void ComplexButReasonableSvg_IsDrawn()
    {
        using var svg = LoadSvg(
            """
            <defs>
                <filter id="shadow"><feGaussianBlur in="SourceAlpha" stdDeviation="2" /><feOffset dy="1" /><feBlend in2="SourceGraphic" /></filter>
                <pattern id="hatch" width="6" height="6" patternUnits="userSpaceOnUse"><path d="M0 6L6 0" stroke="black" /></pattern>
                <g id="marker"><circle r="3" fill="white" stroke="blue" /></g>
            </defs>
            """ +
            string.Concat(Enumerable.Range(0, 100).Select(x => $"""<rect x="{x}" y="{x}" width="20" height="10" filter="url(#shadow)" />""")) +
            string.Concat(Enumerable.Range(0, 100).Select(x => $"""<rect x="{x}" y="{x}" width="20" height="10" fill="url(#hatch)" />""")) +
            string.Concat(Enumerable.Range(0, 20_000).Select(x => $"""<use href="#marker" x="{x % 100}" y="{x % 77}" opacity="0.5" />""")) +
            string.Concat(Enumerable.Range(0, 100).Select(x => $"""<path d="M0 {x}H100" stroke="gray" stroke-dasharray="2 1" />""")));

        Assert.DoesNotThrow(new Action(() => Draw(svg)));
    }

    private static string Repeat(string content, int count) => string.Concat(Enumerable.Repeat(content, count));

    private static SkSvgImage LoadSvg(string content)
    {
        if (!content.StartsWith("<svg"))
            content = $"""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100">{content}</svg>""";

        using var typefaceProvider = new SkTypefaceProvider();
        return new SkSvgImage(content, SkResourceProvider.Local, typefaceProvider, SkFontManager.Global);
    }

    private static void Draw(SkSvgImage svg)
    {
        using var stream = new MemoryStream();
        using var skiaStream = new SkWriteStream(stream);
        using var pdf = SkPdfDocument.Create(skiaStream, new SkPdfDocumentMetadata());

        using var pictureRecorder = new SkPictureRecorder();
        using var recordingCanvas = pictureRecorder.BeginRecording(595, 842);
        recordingCanvas.DrawSvg(svg, 100, 100);
        using var picture = pictureRecorder.EndRecording();

        using var pageCanvas = pdf.BeginPage(595, 842);
        pageCanvas.DrawPicture(picture);
        pdf.EndPage();
        pdf.Close();
    }
}
