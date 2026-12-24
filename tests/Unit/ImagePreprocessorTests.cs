using Aegis.Capture;
using Aegis.Inference;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ImagePreprocessorTests
{
    [Fact]
    public void PreprocessToFloatTensor_ResizesAndNormalizesBgraToNchw()
    {
        // 2x2 BGRA image: top-left red (B=0,G=0,R=255,A=255), others black.
        byte[] pixels =
        [
            0, 0, 255, 255,   0, 0, 0, 255,
            0, 0, 0, 255,     0, 0, 0, 255
        ];

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(pixels, 2, 2, 2, 2, isBgra: true, TensorLayout.Nchw);

        Assert.Equal(3 * 2 * 2, tensor.Length);
        Assert.Equal(1.0f, tensor[0], 3); // R plane top-left
        Assert.Equal(0.0f, tensor[4], 3); // G plane top-left
        Assert.Equal(0.0f, tensor[8], 3); // B plane top-left

        ImagePreprocessor.ClearTensor(tensor);
        Assert.All(tensor, v => Assert.Equal(0.0f, v));
    }

    [Fact]
    public void PreprocessToFloatTensor_MinusOneToOne_MapsZeroToMinusOne_And255ToPlusOne()
    {
        // 1x1 BGRA pixel: B=0, G=128, R=255, A=255
        byte[] pixel = [0, 128, 255, 255];

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixel, 1, 1, 1, 1,
            isBgra: true,
            TensorLayout.Nchw,
            NormalizationMode.MinusOneToOne);

        Assert.Equal(3, tensor.Length);
        Assert.Equal(1.0f, tensor[0], 3);          // R = 255 -> +1.0
        Assert.InRange(tensor[1], -0.01f, 0.01f);  // G = 128 -> ~0.0
        Assert.Equal(-1.0f, tensor[2], 3);         // B = 0 -> -1.0
    }

    [Fact]
    public void PreprocessToFloatTensor_CaffeBgrMean_OutputsBgrMinusTrainingMeans_InNhwc()
    {
        // 1x1 BGRA pixel: B=204, G=117, R=23, A=255
        byte[] pixel = [204, 117, 23, 255];

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixel, 1, 1, 1, 1,
            isBgra: true,
            TensorLayout.Nhwc,
            NormalizationMode.CaffeBgrMean);

        Assert.Equal(3, tensor.Length);
        Assert.Equal(100.0f, tensor[0], 3);   // B: 204 - 104 = +100
        Assert.Equal(0.0f, tensor[1], 3);     // G: 117 - 117 = 0
        Assert.Equal(-100.0f, tensor[2], 3);  // R: 23 - 123 = -100
    }

    [Fact]
    public void PreprocessToFloatTensor_ResizeBeforeCenterCrop_SamplesCenterRegionOnly()
    {
        // 4x4 BGRA image with black border and white 2x2 center
        var pixels = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var isCenter = x is 1 or 2 && y is 1 or 2;
                var val = isCenter ? (byte)255 : (byte)0;
                var offset = (y * 4 + x) * 4;
                pixels[offset] = val;
                pixels[offset + 1] = val;
                pixels[offset + 2] = val;
                pixels[offset + 3] = 255;
            }
        }

        // Virtual 4x4 resize -> center crop 2x2 should yield pure white pixels (255 - Caffe mean)
        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixels, 4, 4, 2, 2,
            isBgra: true,
            TensorLayout.Nhwc,
            NormalizationMode.CaffeBgrMean,
            resizeBeforeCropSize: 4);

        Assert.Equal(3 * 2 * 2, tensor.Length);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(255.0f - ImagePreprocessor.CaffeMeanB, tensor[i * 3], 2);
            Assert.Equal(255.0f - ImagePreprocessor.CaffeMeanG, tensor[i * 3 + 1], 2);
            Assert.Equal(255.0f - ImagePreprocessor.CaffeMeanR, tensor[i * 3 + 2], 2);
        }
    }

    [Fact]
    public void PreprocessToFloatTensor_Letterbox_PreservesAspectRatio_AndPadsWithGray114()
    {
        // 4x2 pure red BGRA image (2:1 aspect ratio) letterboxed into 4x4 destination:
        // scaled size should be 4x2, centered with 1-row gray (114) padding top and bottom.
        var pixels = new byte[4 * 2 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0;     // B
            pixels[i + 1] = 0; // G
            pixels[i + 2] = 255; // R
            pixels[i + 3] = 255; // A
        }

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixels, 4, 2, 4, 4,
            isBgra: true,
            TensorLayout.Nchw,
            NormalizationMode.ZeroToOne,
            resizeMode: ResizeMode.Letterbox);

        var expectedPad = 114.0f / 255.0f;
        var planeSize = 16;

        // Top row (y=0) must be gray (114/255) across R, G, B planes.
        for (var x = 0; x < 4; x++)
        {
            Assert.Equal(expectedPad, tensor[x], 4);
            Assert.Equal(expectedPad, tensor[planeSize + x], 4);
            Assert.Equal(expectedPad, tensor[2 * planeSize + x], 4);
        }

        // Center rows (y=1, y=2) must be pure red (R=1, G=0, B=0).
        for (var y = 1; y <= 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var idx = y * 4 + x;
                Assert.Equal(1.0f, tensor[idx], 4);
                Assert.Equal(0.0f, tensor[planeSize + idx], 4);
                Assert.Equal(0.0f, tensor[2 * planeSize + idx], 4);
            }
        }

        // Bottom row (y=3) must be gray (114/255) across R, G, B planes.
        for (var x = 0; x < 4; x++)
        {
            var idx = 3 * 4 + x;
            Assert.Equal(expectedPad, tensor[idx], 4);
            Assert.Equal(expectedPad, tensor[planeSize + idx], 4);
            Assert.Equal(expectedPad, tensor[2 * planeSize + idx], 4);
        }
    }

    [Fact]
    public void PreprocessToFloatTensor_Letterbox_AutoCropsBlackSidebars_AndKeepsCenterContent()
    {
        // 160x80 BGRA frame with 40px pure black sidebars on left/right and an 80x80 bright red center.
        const int srcW = 160;
        const int srcH = 80;
        const int dstSize = 80;
        var pixels = new byte[srcW * srcH * 4];
        for (var y = 0; y < srcH; y++)
        {
            for (var x = 0; x < srcW; x++)
            {
                var idx = (y * srcW + x) * 4;
                var inCenter = x >= 40 && x < 120;
                pixels[idx] = 0;                         // B
                pixels[idx + 1] = 0;                     // G
                pixels[idx + 2] = inCenter ? (byte)255 : (byte)0; // R
                pixels[idx + 3] = 255;                   // A
            }
        }

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixels, srcW, srcH, dstSize, dstSize,
            isBgra: true,
            TensorLayout.Nchw,
            NormalizationMode.ZeroToOne,
            resizeMode: ResizeMode.Letterbox);

        var planeSize = dstSize * dstSize;
        // Because the 40px black sidebars are cropped away, the 80x80 red center fills the entire 80x80 tensor.
        Assert.Equal(1.0f, tensor[0], 3);               // Top-left R
        Assert.Equal(0.0f, tensor[planeSize], 3);       // Top-left G
        Assert.Equal(0.0f, tensor[2 * planeSize], 3);   // Top-left B
        Assert.Equal(1.0f, tensor[dstSize - 1], 3);     // Top-right R
        Assert.Equal(1.0f, tensor[(dstSize / 2) * dstSize + (dstSize / 2)], 3); // Center R
    }

    [Fact]
    public void TryFindContentBounds_AutoCropsWhiteLightModeSidebars()
    {
        // 160x80 BGRA frame with 40px pure white sidebars (Light Mode) and an 80x80 pure blue center.
        const int srcW = 160;
        const int srcH = 80;
        const int dstSize = 80;
        var pixels = new byte[srcW * srcH * 4];
        for (var y = 0; y < srcH; y++)
        {
            for (var x = 0; x < srcW; x++)
            {
                var idx = (y * srcW + x) * 4;
                var inCenter = x >= 40 && x < 120;
                pixels[idx] = 255;                                // B
                pixels[idx + 1] = inCenter ? (byte)0 : (byte)255; // G
                pixels[idx + 2] = inCenter ? (byte)0 : (byte)255; // R
                pixels[idx + 3] = 255;                            // A
            }
        }

        var found = ImagePreprocessor.TryFindContentBounds(pixels, srcW, srcH, isBgra: true, out var cx, out var cy, out var cw, out var ch);
        Assert.True(found);
        Assert.Equal(40, cx);
        Assert.Equal(0, cy);
        Assert.Equal(80, cw);
        Assert.Equal(80, ch);

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            pixels, srcW, srcH, dstSize, dstSize,
            isBgra: true,
            TensorLayout.Nchw,
            NormalizationMode.ZeroToOne,
            resizeMode: ResizeMode.Letterbox);

        var planeSize = dstSize * dstSize;
        Assert.Equal(0.0f, tensor[0], 3);               // Top-left R (blue center fills frame)
        Assert.Equal(0.0f, tensor[planeSize], 3);       // Top-left G
        Assert.Equal(1.0f, tensor[2 * planeSize], 3);   // Top-left B
    }

    [Fact]
    public void TryFindContentBounds_IgnoresTopBrowserChromeStrip_WhenCroppingBlackSidebars()
    {
        // 200x100 BGRA frame:
        // - Top 10% (y=0..9): simulated gray browser toolbar strip with alternating icons.
        // - Remaining body (y=10..99): 50px black sidebars on left/right and 100px red center video.
        const int srcW = 200;
        const int srcH = 100;
        var pixels = new byte[srcW * srcH * 4];
        for (var y = 0; y < srcH; y++)
        {
            for (var x = 0; x < srcW; x++)
            {
                var idx = (y * srcW + x) * 4;
                if (y < 10)
                {
                    var toolbarVal = (byte)(x % 8 < 4 ? 128 : 180);
                    pixels[idx] = toolbarVal;
                    pixels[idx + 1] = toolbarVal;
                    pixels[idx + 2] = toolbarVal;
                    pixels[idx + 3] = 255;
                }
                else
                {
                    var inVideo = x >= 50 && x < 150;
                    pixels[idx] = 0;
                    pixels[idx + 1] = 0;
                    pixels[idx + 2] = inVideo ? (byte)255 : (byte)0;
                    pixels[idx + 3] = 255;
                }
            }
        }

        var found = ImagePreprocessor.TryFindContentBounds(pixels, srcW, srcH, isBgra: true, out var cx, out _, out var cw, out var ch);
        Assert.True(found);
        Assert.Equal(50, cx);
        Assert.Equal(100, cw);
        Assert.True(ch >= 64);
    }

    [Fact]
    public void PreprocessToFloatTensor_Letterbox_AllBlackFrame_FallsBackWithoutError()
    {
        var black = new byte[128 * 96 * 4];
        var cropped = ImagePreprocessor.TryFindContentBounds(black, 128, 96, isBgra: true, out _, out _, out _, out _);
        Assert.False(cropped);

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(
            black, 128, 96, 32, 32,
            isBgra: true,
            TensorLayout.Nchw,
            NormalizationMode.ZeroToOne,
            resizeMode: ResizeMode.Letterbox);

        Assert.Equal(3 * 32 * 32, tensor.Length);
        Assert.All(tensor, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void PreprocessToFloatTensor_BilinearResize_ProducesIntermediateValues()
    {
        // 2x1 BGRA gradient: left pixel black, right pixel white
        byte[] pixels =
        [
            0, 0, 0, 255,  255, 255, 255, 255
        ];

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(pixels, 2, 1, 3, 1, isBgra: true, TensorLayout.Nchw);

        // Center pixel of 3x1 output should be interpolated right at ~0.5
        Assert.InRange(tensor[1], 0.45f, 0.55f);
        Assert.True(tensor[0] < tensor[1] && tensor[1] < tensor[2]);
    }

    [Fact]
    public void AnalyzeBgraBuffer_DetectsBlackAndUniformFrames_AndAcceptsVariedFrame()
    {
        var black = new byte[16 * 16 * 4];
        var blackStats = Win32WindowCaptureAdapter.AnalyzeBgraBuffer(black, 16, 16);
        Assert.True(blackStats.IsBlankOrUniform);
        Assert.Equal(0.0, blackStats.NonBlackFraction);

        var uniform = new byte[16 * 16 * 4];
        for (var i = 0; i < uniform.Length; i += 4)
        {
            uniform[i] = 120;
            uniform[i + 1] = 120;
            uniform[i + 2] = 120;
            uniform[i + 3] = 255;
        }
        Assert.True(Win32WindowCaptureAdapter.AnalyzeBgraBuffer(uniform, 16, 16).IsBlankOrUniform);

        var varied = new byte[16 * 16 * 4];
        for (var i = 0; i < varied.Length; i += 4)
        {
            var val = (byte)((i / 4) % 2 == 0 ? 20 : 220);
            varied[i] = val;
            varied[i + 1] = val;
            varied[i + 2] = val;
            varied[i + 3] = 255;
        }
        var variedStats = Win32WindowCaptureAdapter.AnalyzeBgraBuffer(varied, 16, 16);
        Assert.False(variedStats.IsBlankOrUniform);
        Assert.True(variedStats.NonBlackFraction > 0.9);
    }
}
