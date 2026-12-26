using NUnit.Framework;
using QuestPDF.Skia;

namespace NativeSkia.Tests;

// When Skia cannot allocate a bitmap, the caller must get an exception.
// The allocPixels methods of Skia abort the process instead (on macOS, .NET hangs at full CPU usage).
public class BitmapAllocationTests
{
    [Test]
    public void Bitmap_InvalidSize()
    {
        AssertAllocationFails(() => new SkBitmap(-1, 100));
    }

    [Test]
    public void Placeholder_InvalidSize()
    {
        AssertAllocationFails(() => SkImage.GeneratePlaceholder(-1, 100, 0xFF64B5F6, 0xFFBA68C8));
    }

    [Test]
    public void Resize_InvalidSize()
    {
        using var data = SkData.FromFile("Input/opaque-image.jpg");
        using var image = SkImage.FromData(data);

        AssertAllocationFails(() => image.ResizeAndCompress(-1, -1, 90, true));
    }

    private static void AssertAllocationFails(Func<IDisposable> action)
    {
        Assert.Throws<InvalidOperationException>(new Action(() => action().Dispose()));
    }
}
