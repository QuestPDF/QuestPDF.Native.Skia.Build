using NUnit.Framework;
using QuestPDF.Skia;

namespace NativeSkia.Tests;

// libjpeg-turbo and libpng report errors with longjmp back to the setjmp in Skia's codecs.
// These tests take that path, so that it also runs under CET shadow stacks in CI (win-x64).
public class InvalidImageTests
{
    [Test]
    public void Jpeg_InvalidHeader()
    {
        // SOI, then a baseline SOF0 marker with zero width and height: libjpeg-turbo fails with JERR_EMPTY_IMAGE
        var content = new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x01, 0x01, 0x11, 0x00
        };

        using var data = SkData.FromBinary(content);
        var exception = Assert.Throws<Exception>(new Action(() => SkImage.FromData(data)));
        Assert.That(exception.Message, Is.EqualTo("Cannot decode the provided image."));
    }

    [Test]
    public void Png_InvalidHeaderChecksum()
    {
        // a wrong CRC of the IHDR chunk (bytes 29-32): libpng fails while Skia reads the header
        var content = File.ReadAllBytes("Input/transparent-image.png");
        content[29] ^= 0xFF;

        using var data = SkData.FromBinary(content);
        var exception = Assert.Throws<Exception>(new Action(() => SkImage.FromData(data)));
        Assert.That(exception.Message, Is.EqualTo("Cannot decode the provided image."));
    }

    [Test]
    public void Png_CorruptedImageData()
    {
        // a changed byte in the second IDAT chunk (it starts at byte 9972): the header is valid,
        // and libpng fails while Skia decodes the pixels
        var content = File.ReadAllBytes("Input/transparent-image.png");
        content[9972 + 8 + 100] ^= 0xFF;

        using var data = SkData.FromBinary(content);
        using var image = SkImage.FromData(data);

        Assert.That(image.Width, Is.EqualTo(800));
        Assert.That(image.Height, Is.EqualTo(600));

        using var resizedImage = image.ResizeAndCompress(200, 150, 90, true);
        Assert.That(resizedImage.Width, Is.EqualTo(200));
        Assert.That(resizedImage.Height, Is.EqualTo(150));
    }
}
