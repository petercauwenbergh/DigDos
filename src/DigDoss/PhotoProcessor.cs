using SkiaSharp;

namespace DigDoss;

public sealed class PhotoException(string message) : Exception(message);

public interface IPhotoProcessor
{
    Task<MemoryStream> Encode(IFormFile file, CancellationToken ct);
}

public sealed class PhotoProcessor(Settings settings) : IPhotoProcessor
{
    public async Task<MemoryStream> Encode(IFormFile file, CancellationToken ct)
    {
        if (file.Length <= 0 || file.Length > settings.MaxBytes)
            throw new PhotoException(string.Format(UiText.T("Kies een foto tot {0:0.#} MB."), settings.MaxBytes / 1048576.0));
        await using var input = file.OpenReadStream();
        var header = new byte[8];
        var read = await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        if (read < 8 || !(header.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || header[0] == 255 && header[1] == 216 && header[2] == 255))
            throw new PhotoException("Kies een JPEG- of PNG-foto.");

        input.Position = 0;
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png))
            throw new PhotoException("De JPEG- of PNG-foto is beschadigd.");
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        var swap = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (finalWidth, finalHeight) = swap ? (height, width) : (width, height);
        if (width < 1 || height < 1 || width > settings.MaxWidth || height > settings.MaxHeight ||
            finalWidth > settings.MaxWidth || finalHeight > settings.MaxHeight || (long)width * height > settings.MaxPixels)
            throw new PhotoException("De foto overschrijdt de maximale afmetingen.");

        ct.ThrowIfCancellationRequested();
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new PhotoException("De foto kon niet volledig worden gedecodeerd.");

        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return EncodeImage(bitmap);
        using var oriented = new SKBitmap(new SKImageInfo(finalWidth, finalHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(oriented);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(Orientation(codec.EncodedOrigin, width, height));
        canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions());
        canvas.Flush();
        return EncodeImage(oriented);
    }

    private MemoryStream EncodeImage(SKBitmap bitmap)
    {
        var jpeg = settings.PhotoFormat == PhotoFileFormat.Jpeg;
        var format = jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
        using var data = bitmap.Encode(format, jpeg ? 90 : 100) ??
            throw new PhotoException("De foto kon niet worden omgezet naar het gekozen formaat.");
        var output = new MemoryStream();
        try
        {
            data.SaveTo(output);
            output.Position = 0;
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static SKMatrix Orientation(SKEncodedOrigin origin, int w, int h)
    {
        var (a, b, c, d, x, y) = origin switch
        {
            SKEncodedOrigin.TopRight => (-1, 0, 0, 1, w, 0),
            SKEncodedOrigin.BottomRight => (-1, 0, 0, -1, w, h),
            SKEncodedOrigin.BottomLeft => (1, 0, 0, -1, 0, h),
            SKEncodedOrigin.LeftTop => (0, 1, 1, 0, 0, 0),
            SKEncodedOrigin.RightTop => (0, -1, 1, 0, h, 0),
            SKEncodedOrigin.RightBottom => (0, -1, -1, 0, h, w),
            SKEncodedOrigin.LeftBottom => (0, 1, -1, 0, 0, w),
            _ => (1, 0, 0, 1, 0, 0)
        };
        return new SKMatrix(a, b, x, c, d, y, 0, 0, 1);
    }
}
