using System.Text;
using Microsoft.AspNetCore.Http;
using SkiaSharp;
using Xunit;

namespace DigDoss.Tests;

public sealed class PhotoTests
{
    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    public async Task WritesRealPngWithExpectedDimensions(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(16, 8);
        bitmap.Erase(SKColors.Orange);
        using var encoded = bitmap.Encode(format, 90);
        using var output = await new PhotoProcessor(new()).Encode(Upload(encoded.ToArray()), default);
        using var png = SKCodec.Create(output);
        Assert.Equal(SKEncodedImageFormat.Png, png.EncodedFormat);
        Assert.Equal((16, 8), (png.Info.Width, png.Info.Height));
        Assert.Equal(SKEncodedOrigin.TopLeft, png.EncodedOrigin);
    }

    [Fact]
    public async Task EncodesPngInputAsJpegWhenConfigured()
    {
        using var bitmap = new SKBitmap(16, 8);
        bitmap.Erase(SKColors.Orange);
        using var input = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var output = await new PhotoProcessor(new() { PhotoFormat = PhotoFileFormat.Jpeg })
            .Encode(Upload(input.ToArray()), default);
        using var jpeg = SKCodec.Create(output);
        Assert.Equal(SKEncodedImageFormat.Jpeg, jpeg.EncodedFormat);
        Assert.Equal((16, 8), (jpeg.Info.Width, jpeg.Info.Height));
    }

    [Fact]
    public async Task RotatesJpegAccordingToExifAndStripsTheTag()
    {
        using var bitmap = new SKBitmap(16, 8);
        bitmap.Erase(SKColors.Red);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, 16, 4, paint);
        canvas.Flush();
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        var bytes = jpeg.ToArray();
        byte[] exif = Convert.FromHexString("FFE1002245786966000049492A0008000000010012010300010000000600000000000000");
        byte[] withOrientation = [.. bytes[..2], .. exif, .. bytes[2..]];
        using var output = await new PhotoProcessor(new()).Encode(Upload(withOrientation), default);
        using var rotated = SKBitmap.Decode(output.ToArray());
        Assert.Equal((8, 16), (rotated.Width, rotated.Height));
        Assert.True(rotated.GetPixel(0, 0).Red > rotated.GetPixel(0, 0).Blue);
        Assert.True(rotated.GetPixel(7, 0).Blue > rotated.GetPixel(7, 0).Red);
        Assert.DoesNotContain("Exif", Encoding.ASCII.GetString(output.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsWrongFormatTruncatedAndOversizeFiles()
    {
        using var bitmap = new SKBitmap(20, 10);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var processor = new PhotoProcessor(new() { MaxWidth = 16 });
        await Assert.ThrowsAsync<PhotoException>(() => processor.Encode(Upload(png.ToArray()), default));
        processor = new PhotoProcessor(new());
        await Assert.ThrowsAsync<PhotoException>(() => processor.Encode(Upload([137, 80, 78, 71, 13, 10, 26, 10]), default));
        await Assert.ThrowsAsync<PhotoException>(() => processor.Encode(Upload("misleidende extensie"u8.ToArray()), default));
        await Assert.ThrowsAsync<PhotoException>(() => new PhotoProcessor(new() { MaxBytes = 10 }).Encode(Upload(png.ToArray()), default));
    }

    private static FormFile Upload(byte[] value) => new(new MemoryStream(value), 0, value.Length, "photo", "test.jpg");
}
