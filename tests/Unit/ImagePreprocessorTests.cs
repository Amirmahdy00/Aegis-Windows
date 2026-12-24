using Aegis.Capture;
using Aegis.Inference;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ImagePreprocessorTests
{
    [Fact]
    public void PreprocessToFloatTensor_ResizesAndNormalizesBgraToNchw()
    {
        // 2x2 BGRA image: all pure red (B=0, G=0, R=255, A=255)
        byte[] pixels =
        [
            0, 0, 255, 255,  0, 0, 255, 255,
            0, 0, 255, 255,  0, 0, 255, 255
        ];

        var tensor = ImagePreprocessor.PreprocessToFloatTensor(pixels, 2, 2, 4, 4, isBgra: true, TensorLayout.Nchw);

        Assert.Equal(3 * 4 * 4, tensor.Length);
        for (var i = 0; i < 16; i++)
        {
            Assert.Equal(1.0f, tensor[i], 3);       // R plane
            Assert.Equal(0.0f, tensor[16 + i], 3);  // G plane
            Assert.Equal(0.0f, tensor[32 + i], 3);  // B plane
        }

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
        Assert.Equal(1.0f, tensor[0], 3);   // R = 255 -> +1.0
        Assert.InRange(tensor[1], -0.01f, 0.01f); // G = 128 -> ~0.0
        Assert.Equal(-1.0f, tensor[2], 3);  // B = 0 -> -1.0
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
