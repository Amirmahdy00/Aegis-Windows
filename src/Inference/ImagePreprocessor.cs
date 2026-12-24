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
    MinusOneToOne = 1,

    /// <summary>
    /// Caffe/VGG BGR channel order with per-channel mean subtraction [104, 117, 123] and no 1/255 scaling
    /// (Yahoo Open-NSFW / opennsfw2).
    /// </summary>
    CaffeBgrMean = 2
}

/// <summary>
/// Pure in-memory BGRA/RGBA bilinear resize, optional resize-then-center-crop, and normalization
/// into float tensor arrays. Supports both RGB ([0,1] / [-1,1]) and Caffe BGR mean-subtracted
/// Open-NSFW preprocessing. Zero disk writes and zero third-party imaging dependencies.
/// </summary>
public static class ImagePreprocessor
{
    // Training-set channel means in BGR order used by Yahoo Open-NSFW (Caffe / opennsfw2).
    public const float CaffeMeanB = 104.0f;
    public const float CaffeMeanG = 117.0f;
    public const float CaffeMeanR = 123.0f;

    public static float[] PreprocessToFloatTensor(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        bool isBgra = true,
        TensorLayout layout = TensorLayout.Nchw,
        NormalizationMode normalization = NormalizationMode.ZeroToOne,
        int? resizeBeforeCropSize = null)
    {
        if (srcWidth <= 0 || srcHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source dimensions must be positive.");
        if (dstWidth <= 0 || dstHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(dstWidth), "Destination dimensions must be positive.");

        var requiredBytes = checked(srcWidth * srcHeight * 4);
        if (sourcePixels.Length < requiredBytes)
            throw new ArgumentException($"Source buffer length {sourcePixels.Length} is smaller than required {requiredBytes} bytes.", nameof(sourcePixels));

        // When resizeBeforeCropSize is specified (e.g. 256 -> center-crop 224 for Open-NSFW),
        // sample coordinates directly against the resized virtual grid to avoid allocating an
        // intermediate full image buffer.
        var virtualWidth = dstWidth;
        var virtualHeight = dstHeight;
        var cropOffsetX = 0;
        var cropOffsetY = 0;

        if (resizeBeforeCropSize is int preSize)
        {
            if (preSize < dstWidth || preSize < dstHeight)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(resizeBeforeCropSize),
                    $"resizeBeforeCropSize ({preSize}) must be >= destination dimensions ({dstWidth}x{dstHeight}).");
            }

            virtualWidth = preSize;
            virtualHeight = preSize;
            cropOffsetX = (preSize - dstWidth) / 2;
            cropOffsetY = (preSize - dstHeight) / 2;
        }

        var tensor = new float[checked(3 * dstWidth * dstHeight)];
        var planeSize = dstWidth * dstHeight;
        var rIdxOffset = isBgra ? 2 : 0;
        var bIdxOffset = isBgra ? 0 : 2;
        var maxSrcX = srcWidth - 1;
        var maxSrcY = srcHeight - 1;

        for (var y = 0; y < dstHeight; y++)
        {
            var vy = y + cropOffsetY;
            var srcYf = ((vy + 0.5f) * srcHeight / virtualHeight) - 0.5f;
            if (srcYf < 0f) srcYf = 0f;
            else if (srcYf > maxSrcY) srcYf = maxSrcY;

            var y0 = (int)srcYf;
            var y1 = y0 < maxSrcY ? y0 + 1 : maxSrcY;
            var wy1 = srcYf - y0;
            var wy0 = 1.0f - wy1;

            var row0Offset = y0 * srcWidth * 4;
            var row1Offset = y1 * srcWidth * 4;

            for (var x = 0; x < dstWidth; x++)
            {
                var vx = x + cropOffsetX;
                var srcXf = ((vx + 0.5f) * srcWidth / virtualWidth) - 0.5f;
                if (srcXf < 0f) srcXf = 0f;
                else if (srcXf > maxSrcX) srcXf = maxSrcX;

                var x0 = (int)srcXf;
                var x1 = x0 < maxSrcX ? x0 + 1 : maxSrcX;
                var wx1 = srcXf - x0;
                var wx0 = 1.0f - wx1;

                var w00 = wy0 * wx0;
                var w01 = wy0 * wx1;
                var w10 = wy1 * wx0;
                var w11 = wy1 * wx1;

                var i00 = row0Offset + x0 * 4;
                var i01 = row0Offset + x1 * 4;
                var i10 = row1Offset + x0 * 4;
                var i11 = row1Offset + x1 * 4;

                var rVal = w00 * sourcePixels[i00 + rIdxOffset] +
                           w01 * sourcePixels[i01 + rIdxOffset] +
                           w10 * sourcePixels[i10 + rIdxOffset] +
                           w11 * sourcePixels[i11 + rIdxOffset];

                var gVal = w00 * sourcePixels[i00 + 1] +
                           w01 * sourcePixels[i01 + 1] +
                           w10 * sourcePixels[i10 + 1] +
                           w11 * sourcePixels[i11 + 1];

                var bVal = w00 * sourcePixels[i00 + bIdxOffset] +
                           w01 * sourcePixels[i01 + bIdxOffset] +
                           w10 * sourcePixels[i10 + bIdxOffset] +
                           w11 * sourcePixels[i11 + bIdxOffset];

                float c0;
                float c1;
                float c2;

                if (normalization == NormalizationMode.CaffeBgrMean)
                {
                    // Open-NSFW expects BGR order with training mean subtracted and no 1/255 scaling.
                    c0 = bVal - CaffeMeanB;
                    c1 = gVal - CaffeMeanG;
                    c2 = rVal - CaffeMeanR;
                }
                else
                {
                    c0 = NormalizeChannel(rVal, normalization);
                    c1 = NormalizeChannel(gVal, normalization);
                    c2 = NormalizeChannel(bVal, normalization);
                }

                var pixelOffset = y * dstWidth + x;
                if (layout == TensorLayout.Nchw)
                {
                    tensor[pixelOffset] = c0;
                    tensor[planeSize + pixelOffset] = c1;
                    tensor[2 * planeSize + pixelOffset] = c2;
                }
                else
                {
                    var dstIndex = pixelOffset * 3;
                    tensor[dstIndex] = c0;
                    tensor[dstIndex + 1] = c1;
                    tensor[dstIndex + 2] = c2;
                }
            }
        }

        return tensor;
    }

    private static float NormalizeChannel(float value, NormalizationMode mode)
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
