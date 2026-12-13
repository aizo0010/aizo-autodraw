using System;
using System.Collections.Generic;
using System.Numerics;
using SkiaSharp;

namespace AizoAutoDraw.Core.Humanize;

public static class LineartExtractor
{
    // Clockwise 8-neighbor offsets: N, NE, E, SE, S, SW, W, NW
    private static readonly int[] CwDx = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly int[] CwDy = { -1, -1, 0, 1, 1, 1, 0, -1 };

    // Orthogonal-first 8-neighbor offsets for chain tracing
    private static readonly int[] TraceDx = { 1, 0, -1, 0, 1, -1, -1, 1 };
    private static readonly int[] TraceDy = { 0, 1, 0, -1, 1, 1, -1, -1 };

    public static unsafe List<List<Vector2>> ExtractCenterlineSkeleton(
        SKBitmap bitmap,
        byte darknessThreshold = 140,
        byte alphaThreshold = 128,
        int minContourLength = 4)
    {
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return new List<List<Vector2>>();

        SKBitmap? converted = null;
        SKBitmap bgra = bitmap;
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            converted = ConvertToBgra8888(bitmap);
            bgra = converted;
        }
        try
        {
            int width = bgra.Width;
            int height = bgra.Height;
            var mask = new byte[width, height];
            byte* ptr = (byte*)bgra.GetPixels().ToPointer();
            int rowBytes = bgra.RowBytes;

            for (int y = 0; y < height; y++)
            {
                byte* row = ptr + y * rowBytes;
                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    byte b = row[off];
                    byte g = row[off + 1];
                    byte r = row[off + 2];
                    byte a = row[off + 3];

                    if (a >= alphaThreshold)
                    {
                        float lum = 0.299f * r + 0.587f * g + 0.114f * b;
                        if (lum <= darknessThreshold)
                            mask[x, y] = 1;
                    }
                }
            }

            return ExtractCenterlineSkeleton(mask, minContourLength);
        }
        finally
        {
            converted?.Dispose();
        }
    }

    public static List<List<Vector2>> ExtractCenterlineSkeleton(
        byte[,] binaryMask,
        int minContourLength = 4)
    {
        if (binaryMask is null)
            return new List<List<Vector2>>();

        int width = binaryMask.GetLength(0);
        int height = binaryMask.GetLength(1);
        if (width <= 0 || height <= 0)
            return new List<List<Vector2>>();

        int minLen = Math.Max(1, minContourLength);
        byte[,] skeleton = ThinZhangSuen(binaryMask);
        RemoveRedundantSkeletonPixels(skeleton);
        if (minLen > 1)
        {
            PruneShortSpurs(skeleton, minLen);
            RemoveRedundantSkeletonPixels(skeleton);
        }

        return TraceSkeletonChains(skeleton, minLen);
    }

    public static unsafe List<List<Vector2>> ExtractXDoGLines(
        SKBitmap bitmap,
        double sigma = 0.85,
        double k = 1.6,
        double p = 18.0,
        double epsilon = 0.02,
        double phi = 12.0,
        int minContourLength = 4)
    {
        if (bitmap is null || bitmap.Width < 3 || bitmap.Height < 3)
            return new List<List<Vector2>>();

        SKBitmap? converted = null;
        SKBitmap bgra = bitmap;
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            converted = ConvertToBgra8888(bitmap);
            bgra = converted;
        }
        try
        {
            int width = bgra.Width;
            int height = bgra.Height;
            int total = width * height;

            // 1. Extract normalized grayscale luminance [0..1] (transparent treated as white paper)
            float[] gray = new float[total];
            byte* ptr = (byte*)bgra.GetPixels().ToPointer();
            int rowBytes = bgra.RowBytes;

            for (int y = 0; y < height; y++)
            {
                byte* row = ptr + y * rowBytes;
                int dstRow = y * width;
                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    byte b = row[off];
                    byte g = row[off + 1];
                    byte r = row[off + 2];
                    byte a = row[off + 3];
                    gray[dstRow + x] = a < 128
                        ? 1.0f
                        : (0.299f * r + 0.587f * g + 0.114f * b) * (1f / 255f);
                }
            }

            // 2. Separable Gaussian blurs at sigma and k * sigma
            double s1 = Math.Clamp(sigma, 0.3, 6.0);
            double s2 = Math.Clamp(s1 * Math.Max(1.1, k), 0.4, 12.0);
            float[] g1 = SeparableGaussianBlur(gray, width, height, s1);
            float[] g2 = SeparableGaussianBlur(gray, width, height, s2);

            // 3. XDoG response: D = (1 + p) * G(sigma) - p * G(k * sigma) + soft tanh threshold
            byte[,] binary = new byte[width, height];
            double onePlusP = 1.0 + p;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x;
                    double d = onePlusP * g1[idx] - p * g2[idx];
                    double tone = d >= epsilon
                        ? 1.0
                        : 1.0 + Math.Tanh(phi * (d - epsilon));

                    if (tone < 0.5)
                        binary[x, y] = 1;
                }
            }

            // 4. Zhang-Suen thinning + redundant L-corner cleanup + spur pruning + chain tracing
            int minLen = Math.Max(1, minContourLength);
            byte[,] skeleton = ThinZhangSuen(binary);
            RemoveRedundantSkeletonPixels(skeleton);
            if (minLen > 1)
            {
                PruneShortSpurs(skeleton, minLen);
                RemoveRedundantSkeletonPixels(skeleton);
            }

            return TraceSkeletonChains(skeleton, minLen);
        }
        finally
        {
            converted?.Dispose();
        }
    }

    public static List<List<Vector2>> TraceSkeletonChains(byte[,] skeleton, int minContourLength = 4)
    {
        if (skeleton is null)
            return new List<List<Vector2>>();

        int width = skeleton.GetLength(0);
        int height = skeleton.GetLength(1);
        if (width <= 0 || height <= 0)
            return new List<List<Vector2>>();

        int minLen = Math.Max(1, minContourLength);
        var isJunction = new bool[width, height];
        var degree = new byte[width, height];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (skeleton[x, y] == 0) continue;
            ClassifySkeletonPixel(skeleton, width, height, x, y, out int deg, out int transitions);
            degree[x, y] = (byte)deg;
            isJunction[x, y] = transitions >= 3;
        }

        var visited = new bool[width, height];
        var chains = new List<List<Vector2>>();

        // Helper: walk from a starting pixel along a single unbranched chain until endpoint or junction
        List<Vector2> WalkChain(int startX, int startY, int firstNextX, int firstNextY, bool markStartVisited)
        {
            var chain = new List<Vector2> { new Vector2(startX, startY) };
            if (markStartVisited)
                visited[startX, startY] = true;

            int prevX = startX, prevY = startY;
            int cx = firstNextX, cy = firstNextY;
            float prevDx = cx - prevX;
            float prevDy = cy - prevY;
            float initLen = MathF.Sqrt(prevDx * prevDx + prevDy * prevDy);
            if (initLen > 1e-4f)
            {
                prevDx /= initLen;
                prevDy /= initLen;
            }

            while (true)
            {
                chain.Add(new Vector2(cx, cy));
                if (isJunction[cx, cy])
                    break;

                visited[cx, cy] = true;

                int bestX = -1, bestY = -1;
                float bestScore = float.NegativeInfinity;
                bool bestIsJunction = false;

                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + TraceDx[d];
                    int ny = cy + TraceDy[d];
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                    if (skeleton[nx, ny] == 0) continue;
                    if (nx == prevX && ny == prevY) continue;

                    bool nJunc = isJunction[nx, ny];
                    if (!nJunc && visited[nx, ny]) continue;

                    // Prevent immediately jumping back to the starting junction on a 2-px loop
                    if (nJunc && nx == startX && ny == startY && chain.Count < 3) continue;

                    bool isOrtho = d < 4;
                    float len = isOrtho ? 1f : 1.41421356f;
                    float ndx = TraceDx[d] / len;
                    float ndy = TraceDy[d] / len;
                    float score = (ndx * prevDx + ndy * prevDy) + (isOrtho ? 0.12f : 0f);
                    // Prefer continuing along non-junction pixels before terminating at a junction if both exist
                    if (!nJunc) score += 0.25f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestX = nx;
                        bestY = ny;
                        bestIsJunction = nJunc;
                    }
                }

                if (bestX < 0)
                    break;

                float sdx = bestX - cx;
                float sdy = bestY - cy;
                float sLen = MathF.Sqrt(sdx * sdx + sdy * sdy);
                if (sLen > 1e-4f)
                {
                    prevDx = sdx / sLen;
                    prevDy = sdy / sLen;
                }

                prevX = cx;
                prevY = cy;
                cx = bestX;
                cy = bestY;

                if (bestIsJunction)
                {
                    chain.Add(new Vector2(cx, cy));
                    break;
                }
            }

            return chain;
        }

        // Pass 1: Trace all chains starting from endpoints (degree == 1)
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (skeleton[x, y] == 0 || visited[x, y] || isJunction[x, y] || degree[x, y] != 1)
                continue;

            int nx = -1, ny = -1;
            for (int d = 0; d < 8; d++)
            {
                int tx = x + TraceDx[d];
                int ty = y + TraceDy[d];
                if (tx < 0 || tx >= width || ty < 0 || ty >= height) continue;
                if (skeleton[tx, ty] == 0) continue;
                if (!isJunction[tx, ty] && visited[tx, ty]) continue;
                nx = tx;
                ny = ty;
                break;
            }

            if (nx < 0)
            {
                visited[x, y] = true;
                if (minLen <= 1)
                    chains.Add(new List<Vector2> { new Vector2(x, y) });
                continue;
            }

            var chain = WalkChain(x, y, nx, ny, markStartVisited: true);
            if (chain.Count >= minLen)
                chains.Add(chain);
        }

        // Pass 2: Trace junction-to-junction chains
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (skeleton[x, y] == 0 || !isJunction[x, y])
                continue;

            for (int d = 0; d < 8; d++)
            {
                int nx = x + TraceDx[d];
                int ny = y + TraceDy[d];
                if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                if (skeleton[nx, ny] == 0 || isJunction[nx, ny] || visited[nx, ny]) continue;

                var chain = WalkChain(x, y, nx, ny, markStartVisited: false);
                if (chain.Count >= minLen)
                    chains.Add(chain);
            }
        }

        // Pass 3: Trace closed loops (remaining unvisited non-junction pixels)
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (skeleton[x, y] == 0 || visited[x, y] || isJunction[x, y])
                continue;

            int nx = -1, ny = -1;
            for (int d = 0; d < 8; d++)
            {
                int tx = x + TraceDx[d];
                int ty = y + TraceDy[d];
                if (tx < 0 || tx >= width || ty < 0 || ty >= height) continue;
                if (skeleton[tx, ty] == 0 || visited[tx, ty]) continue;
                nx = tx;
                ny = ty;
                break;
            }

            if (nx < 0)
            {
                visited[x, y] = true;
                if (minLen <= 1)
                    chains.Add(new List<Vector2> { new Vector2(x, y) });
                continue;
            }

            var chain = WalkChain(x, y, nx, ny, markStartVisited: true);
            // Close the loop if the end is 8-adjacent to the start
            if (chain.Count >= 3)
            {
                Vector2 first = chain[0];
                Vector2 last = chain[^1];
                if (MathF.Abs(first.X - last.X) <= 1f && MathF.Abs(first.Y - last.Y) <= 1f)
                    chain.Add(first);
            }

            if (chain.Count >= minLen)
                chains.Add(chain);
        }

        return chains;
    }

    private static unsafe byte[,] ThinZhangSuen(byte[,] binaryMask)
    {
        int width = binaryMask.GetLength(0);
        int height = binaryMask.GetLength(1);

        // 1-px zero-padded flat buffer eliminates boundary checks in the inner loop
        int pw = width + 2;
        int ph = height + 2;
        int total = pw * ph;

        byte[] buf = new byte[total];
        byte[] toRemove = new byte[total];

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            int dstRow = (y + 1) * pw + 1;
            for (int x = 0; x < width; x++)
            {
                if (binaryMask[x, y] != 0)
                {
                    buf[dstRow + x] = 1;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX)
            return new byte[width, height];

        int yStart = minY + 1;
        int yEnd = maxY + 1;
        int xStart = minX + 1;
        int xEnd = maxX + 1;

        fixed (byte* pBuf = buf)
        fixed (byte* pRem = toRemove)
        {
            bool changed = true;
            int maxIter = Math.Max(width, height) + 4;
            int iter = 0;

            while (changed && iter++ < maxIter)
            {
                changed = false;

                for (int step = 0; step < 2; step++)
                {
                    bool stepRemoved = false;

                    for (int y = yStart; y <= yEnd; y++)
                    {
                        byte* rowUp = pBuf + (y - 1) * pw;
                        byte* rowMid = pBuf + y * pw;
                        byte* rowDn = pBuf + (y + 1) * pw;
                        byte* remRow = pRem + y * pw;

                        for (int x = xStart; x <= xEnd; x++)
                        {
                            if (rowMid[x] == 0) continue;

                            byte p2 = rowUp[x];
                            byte p3 = rowUp[x + 1];
                            byte p4 = rowMid[x + 1];
                            byte p5 = rowDn[x + 1];
                            byte p6 = rowDn[x];
                            byte p7 = rowDn[x - 1];
                            byte p8 = rowMid[x - 1];
                            byte p9 = rowUp[x - 1];

                            int b = p2 + p3 + p4 + p5 + p6 + p7 + p8 + p9;
                            if (b < 2 || b > 6) continue;

                            int a = ((p2 == 0 && p3 == 1) ? 1 : 0)
                                  + ((p3 == 0 && p4 == 1) ? 1 : 0)
                                  + ((p4 == 0 && p5 == 1) ? 1 : 0)
                                  + ((p5 == 0 && p6 == 1) ? 1 : 0)
                                  + ((p6 == 0 && p7 == 1) ? 1 : 0)
                                  + ((p7 == 0 && p8 == 1) ? 1 : 0)
                                  + ((p8 == 0 && p9 == 1) ? 1 : 0)
                                  + ((p9 == 0 && p2 == 1) ? 1 : 0);
                            if (a != 1) continue;

                            if (step == 0)
                            {
                                if (p2 * p4 * p6 != 0) continue;
                                if (p4 * p6 * p8 != 0) continue;
                            }
                            else
                            {
                                if (p2 * p4 * p8 != 0) continue;
                                if (p2 * p6 * p8 != 0) continue;
                            }

                            remRow[x] = 1;
                            stepRemoved = true;
                        }
                    }

                    if (stepRemoved)
                    {
                        changed = true;
                        for (int y = yStart; y <= yEnd; y++)
                        {
                            byte* rowMid = pBuf + y * pw;
                            byte* remRow = pRem + y * pw;
                            for (int x = xStart; x <= xEnd; x++)
                            {
                                if (remRow[x] != 0)
                                {
                                    rowMid[x] = 0;
                                    remRow[x] = 0;
                                }
                            }
                        }
                    }
                }
            }
        }

        var result = new byte[width, height];
        for (int y = 0; y < height; y++)
        {
            int srcRow = (y + 1) * pw + 1;
            for (int x = 0; x < width; x++)
                result[x, y] = buf[srcRow + x];
        }

        return result;
    }

    private static void RemoveRedundantSkeletonPixels(byte[,] skeleton)
    {
        int width = skeleton.GetLength(0);
        int height = skeleton.GetLength(1);

        // Sequentially remove redundant 8-connected L-corner / triangle pixels
        // (deg >= 2 && transitions == 1 means all 8-neighbors form a single connected arc,
        // so removing the pixel preserves 8-connectivity while eliminating false deg>=3 bumps).
        for (int pass = 0; pass < 3; pass++)
        {
            bool removedAny = false;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (skeleton[x, y] == 0) continue;
                ClassifySkeletonPixel(skeleton, width, height, x, y, out int deg, out int transitions);
                if (deg >= 2 && transitions == 1)
                {
                    skeleton[x, y] = 0;
                    removedAny = true;
                }
            }

            if (!removedAny)
                break;
        }
    }

    private static void PruneShortSpurs(byte[,] skeleton, int minBranchLength)
    {
        int width = skeleton.GetLength(0);
        int height = skeleton.GetLength(1);
        var path = new List<(int x, int y)>(minBranchLength + 2);

        for (int pass = 0; pass < 4; pass++)
        {
            bool prunedAny = false;

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (skeleton[x, y] == 0) continue;
                ClassifySkeletonPixel(skeleton, width, height, x, y, out int deg, out _);
                if (deg != 1) continue;

                path.Clear();
                int prevX = -1, prevY = -1;
                int cx = x, cy = y;
                bool hitJunction = false;

                while (path.Count < minBranchLength)
                {
                    path.Add((cx, cy));

                    int nextX = -1, nextY = -1;
                    int neighborCount = 0;
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + TraceDx[d];
                        int ny = cy + TraceDy[d];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        if (skeleton[nx, ny] == 0) continue;
                        neighborCount++;
                        if (nx != prevX || ny != prevY)
                        {
                            nextX = nx;
                            nextY = ny;
                        }
                    }

                    if (neighborCount >= 3)
                    {
                        // Current pixel itself is a junction; don't delete it
                        path.RemoveAt(path.Count - 1);
                        hitJunction = true;
                        break;
                    }

                    if (nextX < 0)
                        break;

                    ClassifySkeletonPixel(skeleton, width, height, nextX, nextY, out int nDeg, out int nTrans);
                    if (nDeg >= 3 || nTrans >= 3)
                    {
                        hitJunction = true;
                        break;
                    }

                    prevX = cx;
                    prevY = cy;
                    cx = nextX;
                    cy = nextY;
                }

                if (hitJunction && path.Count > 0 && path.Count < minBranchLength)
                {
                    for (int i = 0; i < path.Count; i++)
                        skeleton[path[i].x, path[i].y] = 0;
                    prunedAny = true;
                }
            }

            if (!prunedAny)
                break;
        }
    }

    private static void ClassifySkeletonPixel(
        byte[,] skeleton,
        int width,
        int height,
        int x,
        int y,
        out int degree,
        out int transitions)
    {
        degree = 0;
        transitions = 0;
        byte prev = 0;
        byte first = 0;

        for (int k = 0; k < 8; k++)
        {
            int nx = x + CwDx[k];
            int ny = y + CwDy[k];
            byte v = (nx >= 0 && nx < width && ny >= 0 && ny < height && skeleton[nx, ny] != 0) ? (byte)1 : (byte)0;
            degree += v;
            if (k == 0)
                first = v;
            else if (prev == 0 && v == 1)
                transitions++;
            prev = v;
        }

        if (prev == 0 && first == 1)
            transitions++;
    }

    private static float[] SeparableGaussianBlur(float[] src, int width, int height, double sigma)
    {
        int radius = Math.Clamp((int)Math.Ceiling(sigma * 3.0), 1, 18);
        int kSize = radius * 2 + 1;
        float[] kernel = new float[kSize];
        double twoSigmaSq = 2.0 * sigma * sigma;
        double sum = 0.0;

        for (int i = -radius; i <= radius; i++)
        {
            double val = Math.Exp(-(i * i) / twoSigmaSq);
            kernel[i + radius] = (float)val;
            sum += val;
        }
        float invSum = (float)(1.0 / sum);
        for (int i = 0; i < kSize; i++)
            kernel[i] *= invSum;

        int total = width * height;
        float[] tmp = new float[total];
        float[] dst = new float[total];

        // Horizontal pass
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                float acc = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = Math.Clamp(x + k, 0, width - 1);
                    acc += src[row + sx] * kernel[k + radius];
                }
                tmp[row + x] = acc;
            }
        }

        // Vertical pass
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * width;
            for (int x = 0; x < width; x++)
            {
                float acc = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = Math.Clamp(y + k, 0, height - 1);
                    acc += tmp[sy * width + x] * kernel[k + radius];
                }
                dst[dstRow + x] = acc;
            }
        }

        return dst;
    }

    private static SKBitmap ConvertToBgra8888(SKBitmap source)
    {
        var converted = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(converted);
        canvas.DrawBitmap(source, 0, 0);
        return converted;
    }
}
