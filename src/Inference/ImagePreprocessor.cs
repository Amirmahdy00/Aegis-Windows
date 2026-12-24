using Aegis.Capture;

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

public enum ResizeMode
{
    /// <summary>Bilinear resize directly to destination dimensions (may distort aspect ratio).</summary>
    Stretch = 0,

    /// <summary>
    /// Aspect-ratio-preserving bilinear resize centered onto the destination canvas with constant gray padding
    /// (default 114, 114, 114 for YOLOv8 / NudeNet v3).
    /// </summary>
    Letterbox = 1
}

/// <summary>
/// Pure in-memory BGRA/RGBA bilinear resize, optional resize-then-center-crop or aspect-ratio-preserving
/// letterbox padding (with zero-allocation uniform-border auto-cropping for Dark/Light/Gray themes),
/// optional explicit CropRect (for Motion ROI), and normalization into float tensor arrays.
/// Zero disk writes and zero third-party imaging dependencies.
/// </summary>
public static class ImagePreprocessor
{
    // Training-set channel means in BGR order used by Yahoo Open-NSFW (Caffe / opennsfw2).
    public const float CaffeMeanB = 104.0f;
    public const float CaffeMeanG = 117.0f;
    public const float CaffeMeanR = 123.0f;

    // Standard YOLOv8 / Ultralytics letterbox fill value.
    public const byte DefaultLetterboxPadValue = 114;

    // Uniform-border auto-crop defaults (handles Dark Mode black, Light Mode white, and solid gray margins).
    public const byte DefaultBorderColorTolerance = 16;
    public const double DefaultTopChromeIgnoreFraction = 0.12;
    public const int MinAutoCropDimension = 64;
    public const int MinAutoCropMarginPx = 8;

    public static float[] PreprocessToFloatTensor(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        bool isBgra = true,
        TensorLayout layout = TensorLayout.Nchw,
        NormalizationMode normalization = NormalizationMode.ZeroToOne,
        int? resizeBeforeCropSize = null,
        ResizeMode resizeMode = ResizeMode.Stretch,
        byte padValue = DefaultLetterboxPadValue,
        CropRect? cropRect = null)
    {
        if (srcWidth <= 0 || srcHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source dimensions must be positive.");
        if (dstWidth <= 0 || dstHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(dstWidth), "Destination dimensions must be positive.");

        var requiredBytes = checked(srcWidth * srcHeight * 4);
        if (sourcePixels.Length < requiredBytes)
            throw new ArgumentException($"Source buffer length {sourcePixels.Length} is smaller than required {requiredBytes} bytes.", nameof(sourcePixels));

        if (resizeMode == ResizeMode.Letterbox)
        {
            return PreprocessLetterbox(sourcePixels, srcWidth, srcHeight, dstWidth, dstHeight, isBgra, layout, normalization, padValue, cropRect);
        }

        // Resolve optional explicit crop box in Stretch mode without allocating a cropped copy buffer.
        var minSrcX = 0;
        var minSrcY = 0;
        var cropW = srcWidth;
        var cropH = srcHeight;
        if (cropRect is CropRect explicitCrop && TryClampCropRect(explicitCrop, srcWidth, srcHeight, out var clamped))
        {
            minSrcX = clamped.X;
            minSrcY = clamped.Y;
            cropW = clamped.Width;
            cropH = clamped.Height;
        }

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
        var maxSrcX = minSrcX + cropW - 1;
        var maxSrcY = minSrcY + cropH - 1;

        for (var y = 0; y < dstHeight; y++)
        {
            var vy = y + cropOffsetY;
            var srcYf = minSrcY + ((vy + 0.5f) * cropH / virtualHeight) - 0.5f;
            if (srcYf < minSrcY) srcYf = minSrcY;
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
                var srcXf = minSrcX + ((vx + 0.5f) * cropW / virtualWidth) - 0.5f;
                if (srcXf < minSrcX) srcXf = minSrcX;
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

                WritePixel(tensor, planeSize, y * dstWidth + x, rVal, gVal, bVal, layout, normalization);
            }
        }

        return tensor;
    }

    /// <summary>
    /// Fast, zero-allocation sampled scan to find the tight bounding box of non-uniform content,
    /// stripping uniform/low-variance borders (Dark Mode black, Light Mode white, or solid gray theme margins).
    /// Ignores the top browser chrome strip (~12% of height) when scanning left/right column borders so
    /// browser toolbars do not preserve large sidebars around vertical video content.
    /// Returns false when no safe crop applies so callers fall back to the full frame.
    /// </summary>
    public static bool TryFindContentBounds(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int srcHeight,
        bool isBgra,
        out int cropX,
        out int cropY,
        out int cropW,
        out int cropH,
        byte colorTolerance = DefaultBorderColorTolerance,
        double topChromeIgnoreFraction = DefaultTopChromeIgnoreFraction)
    {
        cropX = 0;
        cropY = 0;
        cropW = srcWidth;
        cropH = srcHeight;

        if (srcWidth < MinAutoCropDimension || srcHeight < MinAutoCropDimension ||
            sourcePixels.Length < srcWidth * srcHeight * 4)
        {
            return false;
        }

        var rIdxOffset = isBgra ? 2 : 0;
        var bIdxOffset = isBgra ? 0 : 2;
        var stepX = Math.Max(1, srcWidth / 128);
        var stepY = Math.Max(1, srcHeight / 128);
        var anchorInsetX = Math.Min(2, srcWidth / 32);

        var rowSamples = (srcWidth + stepX - 1) / stepX;
        var minRowHits = rowSamples >= 4 ? Math.Max(2, (rowSamples * 2 + 99) / 100) : 1;

        var topAnchorIdx = anchorInsetX * 4;
        var topRefR = sourcePixels[topAnchorIdx + rIdxOffset];
        var topRefG = sourcePixels[topAnchorIdx + 1];
        var topRefB = sourcePixels[topAnchorIdx + bIdxOffset];

        var top = -1;
        for (var y = 0; y < srcHeight; y++)
        {
            if (RowHasContent(sourcePixels, srcWidth, y, stepX, rIdxOffset, bIdxOffset, topRefR, topRefG, topRefB, colorTolerance, minRowHits))
            {
                top = y;
                break;
            }
        }

        if (top < 0)
            return false; // Entire frame is uniform (all-black, all-white, or solid gray).

        var botAnchorIdx = ((srcHeight - 1) * srcWidth + anchorInsetX) * 4;
        var botRefR = sourcePixels[botAnchorIdx + rIdxOffset];
        var botRefG = sourcePixels[botAnchorIdx + 1];
        var botRefB = sourcePixels[botAnchorIdx + bIdxOffset];

        var bottom = top;
        for (var y = srcHeight - 1; y > top; y--)
        {
            if (RowHasContent(sourcePixels, srcWidth, y, stepX, rIdxOffset, bIdxOffset, botRefR, botRefG, botRefB, colorTolerance, minRowHits))
            {
                bottom = y;
                break;
            }
        }

        var spanHeight = bottom - top + 1;
        if (spanHeight < MinAutoCropDimension)
            return false;

        // Ignore the top browser chrome strip (~12% of height) when scanning left and right sidebars
        // so address/tab/bookmark bars don't trick column border detection into keeping sidebars.
        var ignoreRows = topChromeIgnoreFraction > 0.0
            ? (int)Math.Floor(spanHeight * Math.Clamp(topChromeIgnoreFraction, 0.0, 0.35))
            : 0;
        var colScanTop = top + ignoreRows;
        if (bottom - colScanTop + 1 < MinAutoCropDimension)
        {
            colScanTop = top;
        }

        var colSpanHeight = bottom - colScanTop + 1;
        var colSamples = (colSpanHeight + stepY - 1) / stepY;
        var minColHits = colSamples >= 4 ? Math.Max(2, (colSamples * 2 + 99) / 100) : 1;

        var midY = (colScanTop + bottom) / 2;
        var leftAnchorIdx = (midY * srcWidth + anchorInsetX) * 4;
        var leftRefR = sourcePixels[leftAnchorIdx + rIdxOffset];
        var leftRefG = sourcePixels[leftAnchorIdx + 1];
        var leftRefB = sourcePixels[leftAnchorIdx + bIdxOffset];

        var left = -1;
        for (var x = 0; x < srcWidth; x++)
        {
            if (ColumnHasContent(sourcePixels, srcWidth, x, colScanTop, bottom, stepY, rIdxOffset, bIdxOffset, leftRefR, leftRefG, leftRefB, colorTolerance, minColHits))
            {
                left = x;
                break;
            }
        }

        if (left < 0)
            return false;

        var rightAnchorX = srcWidth - 1 - anchorInsetX;
        var rightAnchorIdx = (midY * srcWidth + rightAnchorX) * 4;
        var rightRefR = sourcePixels[rightAnchorIdx + rIdxOffset];
        var rightRefG = sourcePixels[rightAnchorIdx + 1];
        var rightRefB = sourcePixels[rightAnchorIdx + bIdxOffset];

        var right = left;
        for (var x = srcWidth - 1; x > left; x--)
        {
            if (ColumnHasContent(sourcePixels, srcWidth, x, colScanTop, bottom, stepY, rIdxOffset, bIdxOffset, rightRefR, rightRefG, rightRefB, colorTolerance, minColHits))
            {
                right = x;
                break;
            }
        }

        var candidateW = right - left + 1;
        var candidateH = bottom - top + 1;
        if (candidateW < MinAutoCropDimension || candidateH < MinAutoCropDimension)
            return false;

        var minTrimX = Math.Max(MinAutoCropMarginPx, srcWidth / 32);
        var minTrimY = Math.Max(MinAutoCropMarginPx, srcHeight / 32);
        var trimmedX = srcWidth - candidateW;
        var trimmedY = srcHeight - candidateH;

        if (trimmedX < minTrimX && trimmedY < minTrimY)
            return false;

        cropX = left;
        cropY = top;
        cropW = candidateW;
        cropH = candidateH;
        return true;
    }

    private static bool TryClampCropRect(CropRect crop, int srcWidth, int srcHeight, out CropRect clamped)
    {
        clamped = default;
        if (crop.Width <= 0 || crop.Height <= 0)
            return false;

        var x0 = Math.Clamp(crop.X, 0, srcWidth - 1);
        var y0 = Math.Clamp(crop.Y, 0, srcHeight - 1);
        var x1 = Math.Clamp(crop.X + crop.Width, x0 + 1, srcWidth);
        var y1 = Math.Clamp(crop.Y + crop.Height, y0 + 1, srcHeight);
        var w = x1 - x0;
        var h = y1 - y0;
        if (w <= 0 || h <= 0)
            return false;

        clamped = new CropRect(x0, y0, w, h);
        return true;
    }

    private static bool RowHasContent(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int y,
        int stepX,
        int rIdxOffset,
        int bIdxOffset,
        byte refR,
        byte refG,
        byte refB,
        byte colorTolerance,
        int minHits)
    {
        var rowOffset = y * srcWidth * 4;
        var hits = 0;
        for (var x = 0; x < srcWidth; x += stepX)
        {
            var idx = rowOffset + x * 4;
            var dr = Math.Abs(sourcePixels[idx + rIdxOffset] - refR);
            var dg = Math.Abs(sourcePixels[idx + 1] - refG);
            var db = Math.Abs(sourcePixels[idx + bIdxOffset] - refB);
            if (dr > colorTolerance || dg > colorTolerance || db > colorTolerance)
            {
                hits++;
                if (hits >= minHits)
                    return true;
            }
        }
        return false;
    }

    private static bool ColumnHasContent(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int x,
        int top,
        int bottom,
        int stepY,
        int rIdxOffset,
        int bIdxOffset,
        byte refR,
        byte refG,
        byte refB,
        byte colorTolerance,
        int minHits)
    {
        var stride = srcWidth * 4;
        var xOffset = x * 4;
        var hits = 0;
        for (var y = top; y <= bottom; y += stepY)
        {
            var idx = y * stride + xOffset;
            var dr = Math.Abs(sourcePixels[idx + rIdxOffset] - refR);
            var dg = Math.Abs(sourcePixels[idx + 1] - refG);
            var db = Math.Abs(sourcePixels[idx + bIdxOffset] - refB);
            if (dr > colorTolerance || dg > colorTolerance || db > colorTolerance)
            {
                hits++;
                if (hits >= minHits)
                    return true;
            }
        }
        return false;
    }

    private static float[] PreprocessLetterbox(
        ReadOnlySpan<byte> sourcePixels,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        bool isBgra,
        TensorLayout layout,
        NormalizationMode normalization,
        byte padValue,
        CropRect? explicitCrop)
    {
        int cropX;
        int cropY;
        int cropW;
        int cropH;

        if (explicitCrop is CropRect roi && TryClampCropRect(roi, srcWidth, srcHeight, out var clamped))
        {
            cropX = clamped.X;
            cropY = clamped.Y;
            cropW = clamped.Width;
            cropH = clamped.Height;
        }
        else if (!TryFindContentBounds(sourcePixels, srcWidth, srcHeight, isBgra, out cropX, out cropY, out cropW, out cropH))
        {
            cropX = 0;
            cropY = 0;
            cropW = srcWidth;
            cropH = srcHeight;
        }

        var scale = Math.Min((float)dstWidth / cropW, (float)dstHeight / cropH);
        var scaledW = Math.Clamp((int)Math.Round(cropW * scale), 1, dstWidth);
        var scaledH = Math.Clamp((int)Math.Round(cropH * scale), 1, dstHeight);
        var padX = (dstWidth - scaledW) / 2;
        var padY = (dstHeight - scaledH) / 2;

        var tensor = new float[checked(3 * dstWidth * dstHeight)];
        var planeSize = dstWidth * dstHeight;
        var rIdxOffset = isBgra ? 2 : 0;
        var bIdxOffset = isBgra ? 0 : 2;
        var minSrcX = cropX;
        var maxSrcX = cropX + cropW - 1;
        var minSrcY = cropY;
        var maxSrcY = cropY + cropH - 1;

        var padF = (float)padValue;
        var c0Pad = normalization == NormalizationMode.CaffeBgrMean ? padF - CaffeMeanB : NormalizeChannel(padF, normalization);
        var c1Pad = normalization == NormalizationMode.CaffeBgrMean ? padF - CaffeMeanG : NormalizeChannel(padF, normalization);
        var c2Pad = normalization == NormalizationMode.CaffeBgrMean ? padF - CaffeMeanR : NormalizeChannel(padF, normalization);

        for (var y = 0; y < dstHeight; y++)
        {
            var insideY = y >= padY && y < padY + scaledH;
            if (!insideY)
            {
                for (var x = 0; x < dstWidth; x++)
                    WriteNormalizedChannels(tensor, planeSize, y * dstWidth + x, c0Pad, c1Pad, c2Pad, layout);
                continue;
            }

            var sy = y - padY;
            var srcYf = minSrcY + ((sy + 0.5f) * cropH / scaledH) - 0.5f;
            if (srcYf < minSrcY) srcYf = minSrcY;
            else if (srcYf > maxSrcY) srcYf = maxSrcY;

            var y0 = (int)srcYf;
            var y1 = y0 < maxSrcY ? y0 + 1 : maxSrcY;
            var wy1 = srcYf - y0;
            var wy0 = 1.0f - wy1;

            var row0Offset = y0 * srcWidth * 4;
            var row1Offset = y1 * srcWidth * 4;

            for (var x = 0; x < dstWidth; x++)
            {
                var pixelOffset = y * dstWidth + x;
                if (x < padX || x >= padX + scaledW)
                {
                    WriteNormalizedChannels(tensor, planeSize, pixelOffset, c0Pad, c1Pad, c2Pad, layout);
                    continue;
                }

                var sx = x - padX;
                var srcXf = minSrcX + ((sx + 0.5f) * cropW / scaledW) - 0.5f;
                if (srcXf < minSrcX) srcXf = minSrcX;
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

                WritePixel(tensor, planeSize, pixelOffset, rVal, gVal, bVal, layout, normalization);
            }
        }

        return tensor;
    }

    private static void WritePixel(
        float[] tensor,
        int planeSize,
        int pixelOffset,
        float rVal,
        float gVal,
        float bVal,
        TensorLayout layout,
        NormalizationMode normalization)
    {
        float c0;
        float c1;
        float c2;

        if (normalization == NormalizationMode.CaffeBgrMean)
        {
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

        WriteNormalizedChannels(tensor, planeSize, pixelOffset, c0, c1, c2, layout);
    }

    private static void WriteNormalizedChannels(
        float[] tensor,
        int planeSize,
        int pixelOffset,
        float c0,
        float c1,
        float c2,
        TensorLayout layout)
    {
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
