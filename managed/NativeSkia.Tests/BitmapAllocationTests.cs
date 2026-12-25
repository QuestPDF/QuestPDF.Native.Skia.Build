using System.Buffers.Binary;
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

    [Test]
    public void Resize_SmallFileWithHugeDimensions()
    {
        // the image keeps its size, so its full bitmap would take over 3 TB
        const int size = 900_000;

        using var data = SkData.FromBinary(CreatePngWithDeclaredSize(size));
        using var image = SkImage.FromData(data);
        Assert.That(image.Width, Is.EqualTo(size));

        AssertAllocationFails(() => image.ResizeAndCompress(size, size, 90, true));
    }

    private static void AssertAllocationFails(Func<IDisposable> action)
    {
        Assert.Throws<InvalidOperationException>(new Action(() => action().Dispose()));
    }

    private static byte[] CreatePngWithDeclaredSize(int size)
    {
        // IHDR chunk: type (bytes 12-15), width (16-19), height (20-23), other fields, CRC (29-32)
        var content = File.ReadAllBytes("Input/transparent-image.png");
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(16), size);
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(20), size);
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
