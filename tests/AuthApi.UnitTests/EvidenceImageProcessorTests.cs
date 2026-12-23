using AuthApi.Features.Catalog;
using SkiaSharp;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class EvidenceImageProcessorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"themis-ut-{Guid.NewGuid():N}");

    public EvidenceImageProcessorTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static byte[] CreatePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.CornflowerBlue);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    [Fact]
    public async Task ProcessEvidence_Landscape300x200Png_KeepsSizeAndWritesWebp()
    {
        var result = ImageProcessor.ProcessEvidence(CreatePng(300, 200), _tempDir, "evidence");

        Assert.Equal(300, result.Width);
        Assert.Equal(200, result.Height);
        Assert.Empty(result.Widths);

        var savedPath = Path.Combine(_tempDir, "evidence.webp");
        Assert.True(File.Exists(savedPath));
        Assert.Equal("webp", ImageProcessor.Detect(await File.ReadAllBytesAsync(savedPath)));
    }

    [Fact]
    public void ProcessEvidence_InvalidMagicBytes_ThrowsAndWritesNothing()
    {
        Assert.Throws<ImageRejectedException>(() =>
            ImageProcessor.ProcessEvidence("not a real png"u8.ToArray(), _tempDir, "fake"));
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public void ProcessEvidence_TruncatedPng_ThrowsAndWritesNothing()
    {
        var png = CreatePng(300, 200);

        Assert.Throws<ImageRejectedException>(() =>
            ImageProcessor.ProcessEvidence(png[..(png.Length / 2)], _tempDir, "truncated"));
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public void ProcessEvidence_SmallerThanProductPhotoMinimum_IsAccepted()
    {
        var result = ImageProcessor.ProcessEvidence(CreatePng(120, 90), _tempDir, "small");

        Assert.Equal(120, result.Width);
        Assert.Equal(90, result.Height);
    }
}
