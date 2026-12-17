using System;
using System.IO;
using System.Text;
using ImageMagick;

namespace ShopifyCrm.Services
{
    public sealed class SourceConversionException(string detailVi, Exception? inner = null)
        : Exception(detailVi, inner)
    {
        public string DetailVi { get; } = detailVi;
    }

    // If ConversionResult is already defined elsewhere in this namespace, remove this record.
    public sealed record ConversionResult(byte[]? Png, string SourceFormat, int PageCount);

    public static class SourceConverter
    {
        public const int MaxInputBytes = 25 * 1024 * 1024;
        public const int LongestSide = 2048;
        private const int MinimumSide = 32;

        // Preserve the existing contract: null Png means callers should use the original bytes.
        public static ConversionResult EnsureRaster(byte[] data, string? fileName = null)
        {
            if (data is null || data.Length == 0)
                throw new SourceConversionException("file rỗng");
            if (data.Length > MaxInputBytes)
                throw new SourceConversionException("file lớn hơn 25 MB");

            var format = Sniff(data, fileName);
            if (format == "unknown")
                throw new SourceConversionException("không nhận ra định dạng file");

            var passThrough = format is "png" or "jpg" or "webp";
            var settings = new MagickReadSettings
            {
                BackgroundColor = MagickColors.White,
                FrameIndex = 0,
                FrameCount = 1
            };

            if (format is "pdf" or "ai" or "eps" or "ai-legacy")
            {
                settings.Density = new Density(300, 300);
                settings.Format = format is "eps" or "ai-legacy"
                    ? MagickFormat.Eps : MagickFormat.Pdf;
            }
            else if (format == "svg")
            {
                settings.Density = new Density(300, 300);
                settings.Format = MagickFormat.Svg;
            }

            try
            {
                // Decode even pass-through files to reject corrupt uploads and tiny images.
                using var image = new MagickImage(data, settings);
                if (image.Width < MinimumSide || image.Height < MinimumSide)
                    throw new SourceConversionException("ảnh sau khi chuyển quá nhỏ");

                // Keep the original byte array for normal raster files that already fit.
                // EXIF orientation and alpha handling remain the downstream consumer's job.
                if (passThrough && Math.Max(image.Width, image.Height) <= LongestSide)
                    return new ConversionResult(null, format, 1);

                int pages = 1;
                if (format is "pdf" or "ai")
                {
                    // Best effort: a page count is informational; failure should not
                    // prevent successful rendering of the first page.
                    try
                    {
                        using var info = new MagickImageCollection();
                        info.Ping(data, new MagickReadSettings { Format = MagickFormat.Pdf });
                        pages = Math.Max(1, info.Count);
                    }
                    catch (MagickException)
                    {
                        pages = 1;
                    }
                }

                image.AutoOrient();
                image.ColorSpace = ColorSpace.sRGB;

                // Composite over an opaque white image; no AlphaOption/AlphaOperator,
                // and no reassignment to a 'using var' variable.
                using var output = new MagickImage(MagickColors.White, image.Width, image.Height);
                output.Composite(image, CompositeOperator.Over);

                if (Math.Max(output.Width, output.Height) > LongestSide)
                    output.Resize(new MagickGeometry(LongestSide, LongestSide)
                    {
                        IgnoreAspectRatio = false
                    });

                if (output.Width < MinimumSide || output.Height < MinimumSide)
                    throw new SourceConversionException("ảnh sau khi chuyển quá nhỏ");

                output.Format = MagickFormat.Png;
                output.Strip();
                return new ConversionResult(output.ToByteArray(), format, pages);
            }
            catch (SourceConversionException)
            {
                throw;
            }
            catch (MagickDelegateErrorException ex) when (format is "pdf" or "ai" or "eps" or "ai-legacy")
            {
                throw new SourceConversionException(
                    "không thể đọc " + format.ToUpperInvariant() + ": kiểm tra Ghostscript và quyền thực thi", ex);
            }
            catch (MagickException ex)
            {
                var message = format switch
                {
                    "pdf" => "không đọc được PDF (file lỗi, có mật khẩu hoặc thiếu delegate)",
                    "ai" => "không đọc được AI (hãy lưu file với tùy chọn PDF Compatible)",
                    "heic" => "không đọc được HEIC (kiểm tra codec HEIC)",
                    "avif" => "không đọc được AVIF (kiểm tra codec AVIF)",
                    _ => "không đọc được file " + format.ToUpperInvariant()
                };
                throw new SourceConversionException(message, ex);
            }
        }

        public static string Sniff(byte[] d, string? fileName)
        {
            if (d is null || d.Length == 0) return "unknown";

            bool At(int offset, params byte[] sig)
            {
                if (offset < 0 || d.Length - offset < sig.Length) return false;
                for (int i = 0; i < sig.Length; i++)
                    if (d[offset + i] != sig[i]) return false;
                return true;
            }
            bool Ascii(int offset, string value) => At(offset, Encoding.ASCII.GetBytes(value));
            var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();

            if (At(0, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)) return "png";
            if (At(0, 0xFF, 0xD8, 0xFF)) return "jpg";
            if (Ascii(0, "RIFF") && Ascii(8, "WEBP")) return "webp";
            if (Ascii(0, "GIF87a") || Ascii(0, "GIF89a")) return "gif";
            if (Ascii(0, "BM")) return "bmp";
            if (At(0, 0x49, 0x49, 0x2A, 0x00) || At(0, 0x4D, 0x4D, 0x00, 0x2A)) return "tiff";

            // ISO-BMFF is also used by MP4: do not classify every 'ftyp' as HEIC.
            if (d.Length >= 16 && Ascii(4, "ftyp"))
            {
                for (int offset = 8; offset + 4 <= Math.Min(d.Length, 64); offset += 4)
                {
                    if (offset == 12) continue; // minor_version, not a brand
                    var brand = Encoding.ASCII.GetString(d, offset, 4);
                    if (brand is "avif" or "avis") return "avif";
                    if (brand is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis" or "mif1" or "msf1")
                        return "heic";
                }
            }

            if (Ascii(0, "%PDF")) return ext == ".ai" ? "ai" : "pdf";
            if (Ascii(0, "%!PS") || At(0, 0xC5, 0xD0, 0xD3, 0xC6))
                return ext == ".ai" ? "ai-legacy" : "eps";

            var head = Encoding.UTF8.GetString(d, 0, Math.Min(d.Length, 4096))
                .TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                 head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
                return "svg";

            return "unknown";
        }
    }
}
