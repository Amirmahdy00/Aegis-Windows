namespace Aegis.Inference;

public enum TensorLayout
{
    Nchw = 0,
    Nhwc = 1
}

public enum NormalizationMode
{
    /// <summary>Scales uint8 RGB [0, 255] to float32 [0.0, 1.0].</summary>
    ZeroToOne = 0,

    /// <summary>Scales uint8 RGB [0, 255] to [0.0, 1.0] then normalizes (x - 0.5) / 0.5 to [-1.0, 1.0] (Falconsai ViT).</summary>
    MinusOneToOne = 1
}

/// <summary>
/// Pure in-memory BGRA/RGBA resize and RGB normalization into float tensor arrays.
/// Zero disk writes and zero third-party imaging dependencies.
/// </summary>
public static class ImagePreprocessor
{
    public static float[] PreprocessToFloatTensor(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        bool isBgra = true,
        TensorLayout layout = TensorLayout.Nchw,
        NormalizationMode normalization = NormalizationMode.ZeroToOne)
    {
        if (srcWidth <= 0 || srcHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source dimensions must be positive.");
        if (dstWidth <= 0 || dstHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(dstWidth), "Destination dimensions must be positive.");

        var requiredBytes = checked(srcWidth * srcHeight * 4);
        if (sourcePixels.Length < requiredBytes)
            throw new ArgumentException($"Source buffer length {sourcePixels.Length} is smaller than required {requiredBytes} bytes.", nameof(sourcePixels));

        var tensor = new float[checked(3 * dstWidth * dstHeight)];
        var planeSize = dstWidth * dstHeight;

        for (var y = 0; y < dstHeight; y++)
        {
            var srcY = (int)((long)y * srcHeight / dstHeight);
            if (srcY >= srcHeight) srcY = srcHeight - 1;

            for (var x = 0; x < dstWidth; x++)
            {
                var srcX = (int)((long)x * srcWidth / dstWidth);
                if (srcX >= srcWidth) srcX = srcWidth - 1;

                var srcIndex = (srcY * srcWidth + srcX) * 4;
                var c0 = sourcePixels[srcIndex];
                var c1 = sourcePixels[srcIndex + 1];
                var c2 = sourcePixels[srcIndex + 2];

                var r = NormalizeChannel(isBgra ? c2 : c0, normalization);
                var g = NormalizeChannel(c1, normalization);
                var b = NormalizeChannel(isBgra ? c0 : c2, normalization);

                var pixelOffset = y * dstWidth + x;
                if (layout == TensorLayout.Nchw)
                {
                    tensor[pixelOffset] = r;
                    tensor[planeSize + pixelOffset] = g;
                    tensor[2 * planeSize + pixelOffset] = b;
                }
                else
                {
                    var dstIndex = pixelOffset * 3;
                    tensor[dstIndex] = r;
                    tensor[dstIndex + 1] = g;
                    tensor[dstIndex + 2] = b;
                }
            }
        }

        return tensor;
    }

    private static float NormalizeChannel(byte value, NormalizationMode mode)
    {
        var scaled = value / 255.0f;
        return mode == NormalizationMode.MinusOneToOne
            ? (scaled - 0.5f) / 0.5f
            : scaled;
    }

    public static void ClearTensor(float[]? tensor)
    {
        if (tensor is not null)
            Array.Clear(tensor, 0, tensor.Length);
    }
}
