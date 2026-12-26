using System.Buffers.Binary;
using NUnit.Framework;
using QuestPDF.Skia;
using QuestPDF.Skia.Text;

namespace NativeSkia.Tests;

// A small file can declare huge dimensions. Decoding it would use gigabytes of memory or abort the process,
// so images above 150 megapixels are not loaded.
public class ImageSizeLimitTests
{
    [Test]
    public void Image_AtTheLimit()
    {
        using var data = SkData.FromBinary(CreatePngWithDeclaredSize(15_000, 10_000));
        using var image = SkImage.FromData(data);

        Assert.That(image.Width, Is.EqualTo(15_000));
        Assert.That(image.Height, Is.EqualTo(10_000));
    }

    [TestCase(15_000, 10_001)]
    [TestCase(30_000, 30_000)]
    [TestCase(65_536, 65_536)] // the number of pixels does not fit in a 32-bit integer
    [TestCase(900_000, 900_000)]
    public void Image_AboveTheLimit(int width, int height)
    {
        using var data = SkData.FromBinary(CreatePngWithDeclaredSize(width, height));

        var exception = Assert.Throws<Exception>(new Action(() => SkImage.FromData(data)));
        Assert.That(exception.Message, Is.EqualTo("Cannot decode the provided image."));
    }

    [Test]
    public void Svg_EmbeddedImage()
    {
        var pdf = DrawSvgWithEmbeddedImage(File.ReadAllBytes("Input/transparent-image.png"));
        Assert.That(ContainsImage(pdf), Is.True);
    }

    [TestCase(15_000, 10_001)]
    [TestCase(30_000, 30_000)]
    [TestCase(65_536, 65_536)]
    public void Svg_EmbeddedImageAboveTheLimitIsNotDrawn(int width, int height)
    {
        var pdf = DrawSvgWithEmbeddedImage(CreatePngWithDeclaredSize(width, height));
        Assert.That(ContainsImage(pdf), Is.False);
    }

    private static byte[] DrawSvgWithEmbeddedImage(byte[] image)
    {
        var svgContent =
            $"""
             <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="100" height="100">
                 <image width="100" height="100" xlink:href="data:image/png;base64,{Convert.ToBase64String(image)}" />
             </svg>
             """;

        using var typefaceProvider = new SkTypefaceProvider();
        using var svg = new SkSvgImage(svgContent, SkResourceProvider.Local, typefaceProvider, SkFontManager.Global);

        using var memoryStream = new MemoryStream();
        using var skiaStream = new SkWriteStream(memoryStream);
        using var pdf = SkPdfDocument.Create(skiaStream, new SkPdfDocumentMetadata() { CompressDocument = true });

        using var pageCanvas = pdf.BeginPage(100, 100);
        pageCanvas.DrawSvg(svg, 100, 100);

        pdf.EndPage();
        pdf.Close();
        skiaStream.Flush();

        return memoryStream.ToArray();
    }

    private static bool ContainsImage(byte[] pdf)
    {
        return pdf.AsSpan().IndexOf("/Subtype /Image"u8) >= 0;
    }

    private static byte[] CreatePngWithDeclaredSize(int width, int height)
    {
        // IHDR chunk: type (bytes 12-15), width (16-19), height (20-23), other fields, CRC (29-32)
        var content = File.ReadAllBytes("Input/transparent-image.png");
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(content.AsSpan(29), Crc32(content.AsSpan(12, 17)));
        return content;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFF;

        foreach (var value in data)
        {
            crc ^= value;

            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }

        return ~crc;
    }
}
