using Nut.Results;
using SkiaSharp;

namespace Shuffull.Api.Tools
{
    public class ImageManipulator
    {
        // Trilinear: mipmaps keep a large downscale (e.g. 3000x3000 cover art -> 512) from aliasing.
        private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

        // What ImageSharp's JpegEncoder defaulted to before the swap.
        private const int AlbumArtJpegQuality = 75;

        /// <summary>
        /// Pads embedded album art onto a black <paramref name="resolution"/> square and encodes it as JPEG.
        /// Null bytes (no art, or a format we don't take) give a plain black square.
        /// </summary>
        public static Result<byte[]> ToAlbumArtJpeg(byte[]? imageBytes, int resolution)
        {
            SKBitmap art;
            if (imageBytes == null)
            {
                art = GenerateDefaultImage(resolution, resolution);
            }
            else
            {
                // SKBitmap.Decode(byte[]) throws when no codec recognises the bytes, so open the codec first.
                using var codec = SKCodec.Create(new MemoryStream(imageBytes));
                using var decoded = codec == null ? null : SKBitmap.Decode(codec);
                if (decoded == null)
                {
                    return Result.Error<byte[]>("Album art could not be decoded.");
                }
                // Always redrawn, even at the right size, so transparent art lands on black rather than on
                // whatever the JPEG encoder makes of the alpha channel.
                art = ResizeWithPadding(decoded, resolution, resolution);
            }

            using (art)
            using (var jpeg = art.Encode(SKEncodedImageFormat.Jpeg, AlbumArtJpegQuality))
            {
                // Unlike ImageSharp's Save, Encode reports failure by returning null rather than throwing.
                return jpeg == null
                    ? Result.Error<byte[]>("Album art could not be encoded as JPEG.")
                    : Result.Ok(jpeg.ToArray());
            }
        }

        /// <summary>
        /// Crops an artist photo to its centre square, scales it to <paramref name="resolution"/> and encodes it as JPEG,
        /// at album art's quality. Cropped rather than padded like album art: photos are rarely square, and the app shows
        /// them in a circle, where black bars would show.
        /// </summary>
        public static Result<byte[]> ToArtistArtJpeg(byte[] imageBytes, int resolution)
        {
            using var codec = SKCodec.Create(new MemoryStream(imageBytes));
            if (codec == null)
            {
                return Result.Error<byte[]>("The artist photo could not be decoded.");
            }

            // Decode no larger than needed: a JPEG decodes straight to 1/2, 1/4 or 1/8 size, so a camera original
            // doesn't take hundreds of MB on a box with no swap. A format that can't (PNG) decodes full size, so a
            // small file that claims a huge canvas is refused before anything is allocated.
            var shortSide = Math.Min(codec.Info.Width, codec.Info.Height);
            var scaled = shortSide > resolution
                ? codec.GetScaledDimensions((float)resolution / shortSide)
                : codec.Info.Size;
            if ((long)scaled.Width * scaled.Height > MaxDecodedPixels)
            {
                return Result.Error<byte[]>(
                    $"The artist photo is too large to decode ({codec.Info.Width}x{codec.Info.Height}). Send a smaller one.");
            }

            using var decoded = Decode(codec, scaled);
            if (decoded == null)
            {
                return Result.Error<byte[]>("The artist photo could not be decoded.");
            }

            using var art = CropToSquare(decoded, resolution);
            using var jpeg = art.Encode(SKEncodedImageFormat.Jpeg, AlbumArtJpegQuality);
            return jpeg == null
                ? Result.Error<byte[]>("The artist photo could not be encoded as JPEG.")
                : Result.Ok(jpeg.ToArray());
        }

        /// <summary>The most pixels an artist photo may decode to: 25 million, about 100 MB as RGBA.</summary>
        public const long MaxDecodedPixels = 25_000_000;

        private static SKBitmap? Decode(SKCodec codec, SKSizeI size)
        {
            var info = new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            // A truncated file still decodes what it holds; the rest is left blank, as SKBitmap.Decode does.
            if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput)
            {
                return bitmap;
            }
            bitmap.Dispose();
            return null;
        }

        /// <summary>The centre square of <paramref name="image"/>, scaled to <paramref name="size"/>, on black.</summary>
        public static SKBitmap CropToSquare(SKBitmap image, int size)
        {
            var side = Math.Min(image.Width, image.Height);
            var sourceRect = SKRect.Create((image.Width - side) / 2, (image.Height - side) / 2, side, side);
            var finalImage = GenerateDefaultImage(size, size);
            using var source = SKImage.FromBitmap(image);
            using var canvas = new SKCanvas(finalImage);
            canvas.DrawImage(source, sourceRect, SKRect.Create(0, 0, size, size), Sampling);
            return finalImage;
        }

        public static SKBitmap ResizeWithPadding(SKBitmap image, int targetWidth, int targetHeight)
        {
            // Calculate aspect-ratio-preserving resize dimensions
            double ratio = Math.Min((double)targetWidth / image.Width, (double)targetHeight / image.Height);
            int newWidth = (int)(image.Width * ratio);
            int newHeight = (int)(image.Height * ratio);

            // Center the resized image on a black canvas of the target size
            int x = (targetWidth - newWidth) / 2;
            int y = (targetHeight - newHeight) / 2;
            var finalImage = GenerateDefaultImage(targetWidth, targetHeight);
            using var source = SKImage.FromBitmap(image);
            using var canvas = new SKCanvas(finalImage);
            canvas.DrawImage(source, SKRect.Create(x, y, newWidth, newHeight), Sampling);

            return finalImage;
        }

        public static SKBitmap GenerateDefaultImage(int targetWidth, int targetHeight)
        {
            var image = new SKBitmap(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
            image.Erase(SKColors.Black);
            return image;
        }
    }
}
