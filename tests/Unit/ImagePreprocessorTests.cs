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
}
