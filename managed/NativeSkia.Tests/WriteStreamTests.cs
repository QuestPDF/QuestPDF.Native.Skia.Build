using NUnit.Framework;
using QuestPDF.Skia;

namespace NativeSkia.Tests;

public class WriteStreamTests
{
    // An exception thrown by the target stream must reach the caller. Without the handling in SkWriteStream,
    // it leaves a callback called by native code, which crashes the process.
    [Test]
    public void FailingStream_BufferedContent()
    {
        // a small document stays in the native buffer, so the target stream fails during Flush
        using var stream = new SkWriteStream(new FailingStream());
        WriteDocument(stream, image: null);

        AssertFlushThrows(stream);
    }

    [Test]
    public void FailingStream_ContentLargerThanBuffer()
    {
        // the image does not fit in the native buffer, so the target stream fails while Skia writes the document
        using var data = SkData.FromFile("Input/image.jpg");
        using var image = SkImage.FromData(data);

        using var stream = new SkWriteStream(new FailingStream());
        Assert.DoesNotThrow(new Action(() => WriteDocument(stream, image)));

        AssertFlushThrows(stream);
    }

    [Test]
    public void DisposeWritesBufferedContent()
    {
        using var memoryStream = new MemoryStream();

        using (var stream = new SkWriteStream(memoryStream))
        {
            WriteDocument(stream, image: null);
            Assert.That(memoryStream.Length, Is.Zero);
        }

        var content = System.Text.Encoding.ASCII.GetString(memoryStream.ToArray());
        Assert.That(content, Does.StartWith("%PDF-"));
        Assert.That(content.TrimEnd(), Does.EndWith("%%EOF"));
    }

    private static void AssertFlushThrows(SkWriteStream stream)
    {
        var exception = Assert.Throws<IOException>(new Action(stream.Flush));
        Assert.That(exception.Message, Is.EqualTo(FailingStream.ErrorMessage));
    }

    private static void WriteDocument(SkWriteStream stream, SkImage? image)
    {
        using var pdf = SkPdfDocument.Create(stream, new SkPdfDocumentMetadata { CompressDocument = true });
        using var canvas = pdf.BeginPage(400, 300);

        if (image != null)
            canvas.DrawImage(image, 400, 300);

        pdf.EndPage();
        pdf.Close();
    }
}
