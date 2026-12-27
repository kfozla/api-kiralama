using SkiaSharp;

namespace api_kiralama.Services;

internal sealed record WebpSet(byte[] Large, byte[] Medium, byte[] Thumb);

internal static class EmlakFotografOptimizer
{
    // Limit simultaneous full-resolution decodes across manual and Drive imports.
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);
    private const int LargeEdge = 1920;
    private static readonly SKSamplingOptions Sampling =
        new(SKFilterMode.Linear, SKMipmapMode.Linear);

    internal static async Task<WebpSet> CreateAsync(IFormFile file)
    {
        await DecodeSlot.WaitAsync();
        try
        {
            using var input = file.OpenReadStream();
            using var data = SKData.Create(input);
            using var codec = data == null ? null : SKCodec.Create(data);
            if (codec == null || codec.EncodedFormat is not
                (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
                throw InvalidPhoto();

            var info = codec.Info;
            var edge = Math.Max(info.Width, info.Height);
            if (info.Width <= 0 || info.Height <= 0 || edge > 16384 ||
                (long)info.Width * info.Height > 50_000_000)
                throw new ArgumentException("Fotoğraf en fazla 50 megapiksel ve uzun kenarı 16.384 piksel olabilir.");
            if (codec.FrameCount > 1)
                throw new ArgumentException("Hareketli görsel yerine tek kare fotoğraf seçin.");

            var origin = codec.EncodedOrigin;
            var size = Fit(info.Width, info.Height, LargeEdge);
            // Ask the JPEG decoder for a smaller bitmap only when it can supply
            // at least the target resolution. Preserve the original aspect ratio.
            var decode = new SKSizeI(info.Width, info.Height);
            if (codec.EncodedFormat == SKEncodedImageFormat.Jpeg && edge > LargeEdge)
            {
                var scaled = codec.GetScaledDimensions((float)LargeEdge / edge);
                if (scaled.Width >= size.Width && scaled.Height >= size.Height)
                    decode = scaled;
            }

            using var large = Render(codec, decode, size, origin);
            using var medium = Resize(large, 800);
            using var thumb = Resize(large, 256);
            return new WebpSet(Encode(large, 86), Encode(medium, 82), Encode(thumb, 78));
        }
        finally
        {
            DecodeSlot.Release();
        }
    }

    private static ArgumentException InvalidPhoto() =>
        new("Fotoğraf bozuk veya okunamadı. Geçerli bir JPEG, PNG veya WebP seçin.");

    private static SKSizeI Fit(int width, int height, int limit)
    {
        var scale = Math.Min(1d, (double)limit / Math.Max(width, height));
        return new SKSizeI(Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static SKBitmap Render(SKCodec codec, SKSizeI decode, SKSizeI size, SKEncodedOrigin origin)
    {
        using var color = SKColorSpace.CreateSrgb();
        using var pixels = new SKBitmap(new SKImageInfo(decode.Width, decode.Height,
            SKColorType.Rgba8888, SKAlphaType.Premul, color));
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
            throw InvalidPhoto();

        pixels.SetImmutable();
        using var image = SKImage.FromBitmap(pixels);
        var w = size.Width;
        var h = size.Height;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var output = new SKBitmap(swap ? h : w, swap ? w : h, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.Transparent);
            // Apply all eight EXIF orientations to the pixels before discarding metadata.
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Translate(w, 0); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.Translate(w, h); canvas.Scale(-1, -1); break;
                case SKEncodedOrigin.BottomLeft: canvas.Translate(0, h); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(h, 0); canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(h, w); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0, w); canvas.RotateDegrees(-90); break;
            }
            canvas.DrawImage(image, SKRect.Create(w, h), Sampling, null);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static SKBitmap Resize(SKBitmap source, int edge) =>
        source.Resize(Fit(source.Width, source.Height, edge), Sampling) ?? throw InvalidPhoto();

    private static byte[] Encode(SKBitmap bitmap, int quality)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, quality);
        return data?.ToArray() ?? throw new InvalidOperationException("WebP üretilemedi.");
    }
}
