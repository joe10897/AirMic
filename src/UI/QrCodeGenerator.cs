using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace PortableMic
{
    public enum QrEccLevel
    {
        Low = 0,
        Medium = 1
    }

    /// <summary>
    /// Pure C# 5.0 ISO/IEC 18004 QR Code encoder supporting Byte mode,
    /// Versions 1-6, Error Correction Levels L and M, with crisp GDI+ Bitmap rendering.
    /// </summary>
    public static class QrCodeGenerator
    {
        private struct VersionSpec
        {
            public int Version;
            public int DataCodewords;
            public int EcCodewordsPerBlock;
            public int NumBlocks;
            public int[] AlignmentCenters;

            public VersionSpec(int version, int dataCodewords, int ecPerBlock, int numBlocks, int[] alignmentCenters)
            {
                Version = version;
                DataCodewords = dataCodewords;
                EcCodewordsPerBlock = ecPerBlock;
                NumBlocks = numBlocks;
                AlignmentCenters = alignmentCenters;
            }
        }

        // ISO/IEC 18004 Table 9 - Versions 1..6, ECC Level M (equal-size blocks for all V1..V6)
        private static readonly VersionSpec[] _specsM = new VersionSpec[]
        {
            new VersionSpec(1, 16,  10, 1, new int[0]),
            new VersionSpec(2, 28,  16, 1, new int[] { 6, 18 }),
            new VersionSpec(3, 44,  26, 1, new int[] { 6, 22 }),
            new VersionSpec(4, 64,  18, 2, new int[] { 6, 26 }),
            new VersionSpec(5, 86,  24, 2, new int[] { 6, 30 }),
            new VersionSpec(6, 108, 16, 4, new int[] { 6, 34 })
        };

        // ISO/IEC 18004 Table 9 - Versions 1..6, ECC Level L (equal-size blocks for all V1..V6)
        private static readonly VersionSpec[] _specsL = new VersionSpec[]
        {
            new VersionSpec(1, 19,  7,  1, new int[0]),
            new VersionSpec(2, 34,  10, 1, new int[] { 6, 18 }),
            new VersionSpec(3, 55,  15, 1, new int[] { 6, 22 }),
            new VersionSpec(4, 80,  20, 1, new int[] { 6, 26 }),
            new VersionSpec(5, 108, 26, 1, new int[] { 6, 30 }),
            new VersionSpec(6, 136, 18, 2, new int[] { 6, 34 })
        };

        public static bool[,] Encode(string text)
        {
            return Encode(text, QrEccLevel.Medium);
        }

        public static bool[,] Encode(string text, QrEccLevel eccLevel)
        {
            if (text == null)
            {
                text = string.Empty;
            }

            byte[] payload = Encoding.UTF8.GetBytes(text);
            QrEccLevel chosenEcc = eccLevel;
            VersionSpec spec;

            if (!TrySelectVersion(payload.Length, chosenEcc, out spec))
            {
                if (chosenEcc == QrEccLevel.Medium && TrySelectVersion(payload.Length, QrEccLevel.Low, out spec))
                {
                    chosenEcc = QrEccLevel.Low;
                }
                else
                {
                    throw new ArgumentException("Input text exceeds QR Version 6 capacity.");
                }
            }

            byte[] dataCodewords = BuildDataCodewords(payload, spec.DataCodewords);
            byte[] finalCodewords = BuildEccAndInterleave(dataCodewords, spec);

            int size = spec.Version * 4 + 17;
            bool[,] modules = new bool[size, size];
            bool[,] isFunction = new bool[size, size];

            DrawFunctionPatterns(modules, isFunction, spec);
            DrawDataBits(modules, isFunction, finalCodewords, size);

            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            bool[,] bestMatrix = null;

            for (int mask = 0; mask < 8; mask++)
            {
                bool[,] candidate = (bool[,])modules.Clone();
                ApplyMask(candidate, isFunction, size, mask);
                DrawFormatBits(candidate, isFunction, size, chosenEcc, mask);
                int penalty = CalculatePenalty(candidate, size);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMask = mask;
                    bestMatrix = candidate;
                }
            }

            // Ensure bestMatrix is always populated
            if (bestMatrix == null)
            {
                ApplyMask(modules, isFunction, size, bestMask);
                DrawFormatBits(modules, isFunction, size, chosenEcc, bestMask);
                return modules;
            }

            return bestMatrix;
        }

        public static Bitmap GenerateBitmap(string text)
        {
            return GenerateBitmap(text, 220, QrEccLevel.Medium);
        }

        public static Bitmap GenerateBitmap(string text, int targetSizePx)
        {
            return GenerateBitmap(text, targetSizePx, QrEccLevel.Medium);
        }

        public static Bitmap GenerateBitmap(string text, int targetSizePx, QrEccLevel eccLevel)
        {
            if (targetSizePx < 64)
            {
                targetSizePx = 64;
            }

            bool[,] matrix = Encode(text, eccLevel);
            int moduleCount = matrix.GetLength(0);
            int quietZone = 4;
            int totalModules = moduleCount + quietZone * 2;

            int pixelsPerModule = targetSizePx / totalModules;
            if (pixelsPerModule < 1)
            {
                pixelsPerModule = 1;
            }

            int renderedSide = totalModules * pixelsPerModule;
            int finalSize = targetSizePx >= renderedSide ? targetSizePx : renderedSide;
            int offset = (finalSize - renderedSide) / 2;

            Bitmap bmp = new Bitmap(finalSize, finalSize, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                using (SolidBrush darkBrush = new SolidBrush(Color.FromArgb(18, 20, 26)))
                {
                    for (int r = 0; r < moduleCount; r++)
                    {
                        for (int c = 0; c < moduleCount; c++)
                        {
                            if (matrix[r, c])
                            {
                                int x = offset + (c + quietZone) * pixelsPerModule;
                                int y = offset + (r + quietZone) * pixelsPerModule;
                                g.FillRectangle(darkBrush, x, y, pixelsPerModule, pixelsPerModule);
                            }
                        }
                    }
                }
            }

            return bmp;
        }

        private static bool TrySelectVersion(int byteCount, QrEccLevel ecc, out VersionSpec selected)
        {
            VersionSpec[] table = ecc == QrEccLevel.Low ? _specsL : _specsM;
            // Byte mode overhead for V1..V6: 4 bits mode + 8 bits length = 12 bits -> needs ceil((12 + byteCount*8)/8) = byteCount + 2 bytes
            int requiredBits = 4 + 8 + byteCount * 8;
            for (int i = 0; i < table.Length; i++)
            {
                if (requiredBits <= table[i].DataCodewords * 8)
                {
                    selected = table[i];
                    return true;
                }
            }
            selected = table[table.Length - 1];
            return false;
        }

        private static byte[] BuildDataCodewords(byte[] payload, int totalDataCodewords)
        {
            List<bool> bits = new List<bool>(totalDataCodewords * 8);

            // Mode indicator: Byte mode (0100)
            AppendBits(bits, 0x4, 4);

            // Character count indicator: 8 bits for Versions 1-9
            AppendBits(bits, payload.Length, 8);

            // Payload bytes
            for (int i = 0; i < payload.Length; i++)
            {
                AppendBits(bits, payload[i], 8);
            }

            // Terminator: up to 4 zero bits
            int capacityBits = totalDataCodewords * 8;
            int terminatorBits = Math.Min(4, capacityBits - bits.Count);
            AppendBits(bits, 0, terminatorBits);

            // Pad to byte boundary
            while (bits.Count % 8 != 0)
            {
                bits.Add(false);
            }

            byte[] result = new byte[totalDataCodewords];
            int byteIndex = 0;
            for (int i = 0; i < bits.Count; i += 8)
            {
                int val = 0;
                for (int b = 0; b < 8; b++)
                {
                    val = (val << 1) | (bits[i + b] ? 1 : 0);
                }
                result[byteIndex++] = (byte)val;
            }

            // Pad bytes: alternating 0xEC and 0x11
            byte[] padBytes = new byte[] { 0xEC, 0x11 };
            int padIdx = 0;
            while (byteIndex < totalDataCodewords)
            {
                result[byteIndex++] = padBytes[padIdx];
                padIdx = 1 - padIdx;
            }

            return result;
        }

        private static void AppendBits(List<bool> bits, int value, int bitLength)
        {
            for (int i = bitLength - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        private static byte[] BuildEccAndInterleave(byte[] data, VersionSpec spec)
        {
            int numBlocks = spec.NumBlocks;
            int dataPerBlock = spec.DataCodewords / numBlocks;
            int ecPerBlock = spec.EcCodewordsPerBlock;

            byte[][] dataBlocks = new byte[numBlocks][];
            byte[][] ecBlocks = new byte[numBlocks][];
            byte[] divisor = ComputeReedSolomonDivisor(ecPerBlock);

            for (int b = 0; b < numBlocks; b++)
            {
                byte[] block = new byte[dataPerBlock];
                Array.Copy(data, b * dataPerBlock, block, 0, dataPerBlock);
                dataBlocks[b] = block;
                ecBlocks[b] = ComputeReedSolomonRemainder(block, divisor);
            }

            byte[] result = new byte[spec.DataCodewords + numBlocks * ecPerBlock];
            int idx = 0;

            for (int i = 0; i < dataPerBlock; i++)
            {
                for (int b = 0; b < numBlocks; b++)
                {
                    result[idx++] = dataBlocks[b][i];
                }
            }

            for (int i = 0; i < ecPerBlock; i++)
            {
                for (int b = 0; b < numBlocks; b++)
                {
                    result[idx++] = ecBlocks[b][i];
                }
            }

            return result;
        }

        private static byte[] ComputeReedSolomonDivisor(int degree)
        {
            byte[] result = new byte[degree];
            result[degree - 1] = 1;

            byte root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < result.Length; j++)
                {
                    result[j] = GfMultiply(result[j], root);
                    if (j + 1 < result.Length)
                    {
                        result[j] ^= result[j + 1];
                    }
                }
                root = GfMultiply(root, 0x02);
            }
            return result;
        }

        private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor)
        {
            byte[] result = new byte[divisor.Length];
            for (int i = 0; i < data.Length; i++)
            {
                byte factor = (byte)(data[i] ^ result[0]);
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int j = 0; j < divisor.Length; j++)
                {
                    result[j] ^= GfMultiply(divisor[j], factor);
                }
            }
            return result;
        }

        private static byte GfMultiply(byte x, byte y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
        {
            int size = spec.Version * 4 + 17;

            // Timing patterns
            for (int i = 0; i < size; i++)
            {
                SetFunction(modules, isFunction, 6, i, (i % 2) == 0);
                SetFunction(modules, isFunction, i, 6, (i % 2) == 0);
            }

            // Three finder patterns + 1-module separators
            DrawFinderPattern(modules, isFunction, size, 3, 3);
            DrawFinderPattern(modules, isFunction, size, 3, size - 4);
            DrawFinderPattern(modules, isFunction, size, size - 4, 3);

            // Alignment patterns (Versions >= 2)
            int[] centers = spec.AlignmentCenters;
            for (int i = 0; i < centers.Length; i++)
            {
                for (int j = 0; j < centers.Length; j++)
                {
                    bool overlapsFinder =
                        (i == 0 && j == 0) ||
                        (i == 0 && j == centers.Length - 1) ||
                        (i == centers.Length - 1 && j == 0);
                    if (!overlapsFinder)
                    {
                        DrawAlignmentPattern(modules, isFunction, centers[i], centers[j]);
                    }
                }
            }

            // Reserve format information areas (placeholder; actual bits written per mask)
            DrawFormatBits(modules, isFunction, size, QrEccLevel.Medium, 0);
        }

        private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int size, int centerRow, int centerCol)
        {
            for (int dr = -4; dr <= 4; dr++)
            {
                for (int dc = -4; dc <= 4; dc++)
                {
                    int r = centerRow + dr;
                    int c = centerCol + dc;
                    if (r >= 0 && r < size && c >= 0 && c < size)
                    {
                        int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                        bool dark = dist != 2 && dist != 4;
                        SetFunction(modules, isFunction, r, c, dark);
                    }
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int centerRow, int centerCol)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    bool dark = dist != 1;
                    SetFunction(modules, isFunction, centerRow + dr, centerCol + dc, dark);
                }
            }
        }

        private static void DrawFormatBits(bool[,] modules, bool[,] isFunction, int size, QrEccLevel ecc, int mask)
        {
            // ISO 18004 format indicator bits: L = 01 (1), M = 00 (0)
            int eccBits = ecc == QrEccLevel.Low ? 1 : 0;
            int data = (eccBits << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            }
            int bits = ((data << 10) | rem) ^ 0x5412;

            // First copy (around top-left finder)
            for (int i = 0; i <= 5; i++)
            {
                SetFunction(modules, isFunction, i, 8, GetBit(bits, i));
            }
            SetFunction(modules, isFunction, 7, 8, GetBit(bits, 6));
            SetFunction(modules, isFunction, 8, 8, GetBit(bits, 7));
            SetFunction(modules, isFunction, 8, 7, GetBit(bits, 8));
            for (int i = 9; i < 15; i++)
            {
                SetFunction(modules, isFunction, 8, 14 - i, GetBit(bits, i));
            }

            // Second copy (top-right and bottom-left)
            for (int i = 0; i < 8; i++)
            {
                SetFunction(modules, isFunction, 8, size - 1 - i, GetBit(bits, i));
            }
            for (int i = 8; i < 15; i++)
            {
                SetFunction(modules, isFunction, size - 15 + i, 8, GetBit(bits, i));
            }

            // Always-dark module
            SetFunction(modules, isFunction, size - 8, 8, true);
        }

        private static void DrawDataBits(bool[,] modules, bool[,] isFunction, byte[] codewords, int size)
        {
            int bitIndex = 0;
            int totalBits = codewords.Length * 8;
            bool upward = true;

            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6)
                {
                    right = 5;
                }

                for (int step = 0; step < size; step++)
                {
                    int row = upward ? (size - 1 - step) : step;
                    for (int offset = 0; offset < 2; offset++)
                    {
                        int col = right - offset;
                        if (!isFunction[row, col])
                        {
                            bool dark = false;
                            if (bitIndex < totalBits)
                            {
                                dark = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                                bitIndex++;
                            }
                            modules[row, col] = dark;
                        }
                    }
                }
                upward = !upward;
            }
        }

        private static void ApplyMask(bool[,] modules, bool[,] isFunction, int size, int mask)
        {
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (isFunction[r, c])
                    {
                        continue;
                    }

                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = ((r + c) % 2) == 0; break;
                        case 1: invert = (r % 2) == 0; break;
                        case 2: invert = (c % 3) == 0; break;
                        case 3: invert = ((r + c) % 3) == 0; break;
                        case 4: invert = (((r / 2) + (c / 3)) % 2) == 0; break;
                        case 5: invert = (((r * c) % 2) + ((r * c) % 3)) == 0; break;
                        case 6: invert = ((((r * c) % 2) + ((r * c) % 3)) % 2) == 0; break;
                        case 7: invert = ((((r + c) % 2) + ((r * c) % 3)) % 2) == 0; break;
                        default: invert = false; break;
                    }

                    if (invert)
                    {
                        modules[r, c] = !modules[r, c];
                    }
                }
            }
        }

        private static int CalculatePenalty(bool[,] m, int size)
        {
            int penalty = 0;

            // Rule 1: Adjacent modules in row/column with same color
            for (int r = 0; r < size; r++)
            {
                bool runColor = m[r, 0];
                int runLen = 1;
                for (int c = 1; c < size; c++)
                {
                    if (m[r, c] == runColor)
                    {
                        runLen++;
                        if (runLen == 5)
                        {
                            penalty += 3;
                        }
                        else if (runLen > 5)
                        {
                            penalty += 1;
                        }
                    }
                    else
                    {
                        runColor = m[r, c];
                        runLen = 1;
                    }
                }
            }

            for (int c = 0; c < size; c++)
            {
                bool runColor = m[0, c];
                int runLen = 1;
                for (int r = 1; r < size; r++)
                {
                    if (m[r, c] == runColor)
                    {
                        runLen++;
                        if (runLen == 5)
                        {
                            penalty += 3;
                        }
                        else if (runLen > 5)
                        {
                            penalty += 1;
                        }
                    }
                    else
                    {
                        runColor = m[r, c];
                        runLen = 1;
                    }
                }
            }

            // Rule 2: 2x2 blocks of same color
            for (int r = 0; r < size - 1; r++)
            {
                for (int c = 0; c < size - 1; c++)
                {
                    bool color = m[r, c];
                    if (color == m[r, c + 1] && color == m[r + 1, c] && color == m[r + 1, c + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            // Rule 3: Finder-like 1:1:3:1:1 patterns preceded or followed by 4 light modules
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c <= size - 11; c++)
                {
                    if (MatchesFinderLikeHorizontal(m, r, c))
                    {
                        penalty += 40;
                    }
                }
            }
            for (int c = 0; c < size; c++)
            {
                for (int r = 0; r <= size - 11; r++)
                {
                    if (MatchesFinderLikeVertical(m, r, c))
                    {
                        penalty += 40;
                    }
                }
            }

            // Rule 4: Balance of dark and light modules
            int darkCount = 0;
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (m[r, c])
                    {
                        darkCount++;
                    }
                }
            }
            int total = size * size;
            int k = Math.Abs(darkCount * 20 - total * 10) / total;
            penalty += k * 10;

            return penalty;
        }

        private static bool MatchesFinderLikeHorizontal(bool[,] m, int r, int c)
        {
            // 10111010000 or 00001011101
            bool p1 =
                m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] &&
                !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];
            if (p1)
            {
                return true;
            }
            bool p2 =
                !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3] &&
                m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];
            return p2;
        }

        private static bool MatchesFinderLikeVertical(bool[,] m, int r, int c)
        {
            bool p1 =
                m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] &&
                !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];
            if (p1)
            {
                return true;
            }
            bool p2 =
                !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c] &&
                m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];
            return p2;
        }

        private static void SetFunction(bool[,] modules, bool[,] isFunction, int r, int c, bool dark)
        {
            modules[r, c] = dark;
            isFunction[r, c] = true;
        }

        private static bool GetBit(int value, int bitIndex)
        {
            return ((value >> bitIndex) & 1) != 0;
        }
    }
}
