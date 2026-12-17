using System;
using System.Collections.Generic;
using System.Text;

namespace Suran.ShareArk;

/// <summary>
/// 本地二维码生成（字节模式、纠错级别 M）。扫码登录只回一条待编码链接、不回图片，
/// 这里把它编成模块矩阵，界面直接画 SVG，不经过任何第三方二维码服务。
/// 本地二维码编码：登录链接直接在本机画成码，不经过任何第三方二维码服务。
/// 步骤按 ISO/IEC 18004：模式+字符计数+数据 → 分块 RS 纠错 → 交织 → 功能图形 → 8 种掩码择优 → 格式/版本信息。
/// </summary>
internal static class ArkQrCode
{
    // 版本 1-40 在纠错级别 M 下的总码字数、纠错码字数、分块数
    static readonly int[] TotalCodewords = [
        26, 44, 70, 100, 134, 172, 196, 242, 292, 346, 404, 466, 532, 581, 655, 733, 815, 901, 991, 1085,
        1156, 1258, 1364, 1474, 1588, 1706, 1828, 1921, 2051, 2185, 2323, 2465, 2611, 2761, 2876, 3034, 3196, 3362, 3532, 3706
    ];
    static readonly int[] EcCodewords = [
        10, 16, 26, 36, 48, 64, 72, 88, 110, 130, 150, 176, 198, 216, 240, 280, 308, 338, 364, 416,
        442, 476, 504, 560, 588, 644, 700, 728, 784, 812, 868, 924, 980, 1036, 1064, 1120, 1204, 1260, 1316, 1372
    ];
    static readonly int[] BlockCount = [
        1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
        17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49
    ];

    /// <summary>把文本编成二维码模块矩阵，true 表示深色格</summary>
    internal static bool[,] Encode(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        int version = PickVersion(payload.Length);
        if (version == 0)
        {
            throw new Exception("链接太长，单张二维码放不下");
        }
        byte[] codewords = BuildCodewords(payload, version);
        int size = version * 4 + 17;
        bool[,] modules = new bool[size, size];
        bool[,] reserved = new bool[size, size];

        DrawFunctionPatterns(modules, reserved, version);
        DrawData(modules, reserved, codewords);

        int mask = ChooseMask(modules, reserved);
        ApplyMask(modules, reserved, mask);
        DrawFormatInfo(modules, reserved, mask);
        return modules;
    }

    static int PickVersion(int byteCount)
    {
        for (int version = 1; version <= 40; version++)
        {
            int dataCodewords = TotalCodewords[version - 1] - EcCodewords[version - 1];
            int capacityBits = dataCodewords * 8 - 4 - (version < 10 ? 8 : 16);
            if (byteCount * 8 <= capacityBits)
            {
                return version;
            }
        }
        return 0;
    }

    static byte[] BuildCodewords(byte[] payload, int version)
    {
        int total = TotalCodewords[version - 1];
        int ecTotal = EcCodewords[version - 1];
        int dataTotal = total - ecTotal;

        List<bool> bits = new();
        Append(bits, 0b0100, 4);
        Append(bits, payload.Length, version < 10 ? 8 : 16);
        foreach (byte value in payload)
        {
            Append(bits, value, 8);
        }
        int capacity = dataTotal * 8;
        for (int i = 0; i < Math.Min(4, capacity - bits.Count); i++)
        {
            bits.Add(false);
        }
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        byte[] data = new byte[dataTotal];
        for (int i = 0; i < bits.Count / 8; i++)
        {
            data[i] = ReadByte(bits, i);
        }
        for (int i = bits.Count / 8, pad = 0; i < dataTotal; i++, pad++)
        {
            data[i] = pad % 2 == 0 ? (byte)0xEC : (byte)0x11;
        }

        int blocks = BlockCount[version - 1];
        int group2 = total % blocks;
        int group1 = blocks - group2;
        int dataPerGroup1 = dataTotal / blocks;
        int ecPerBlock = total / blocks - dataPerGroup1;

        byte[][] dataBlocks = new byte[blocks][];
        byte[][] ecBlocks = new byte[blocks][];
        int offset = 0;
        for (int block = 0; block < blocks; block++)
        {
            int size = block < group1 ? dataPerGroup1 : dataPerGroup1 + 1;
            dataBlocks[block] = new byte[size];
            Array.Copy(data, offset, dataBlocks[block], 0, size);
            ecBlocks[block] = ReedSolomon(dataBlocks[block], ecPerBlock);
            offset += size;
        }

        byte[] result = new byte[total];
        int index = 0;
        for (int i = 0; i < dataPerGroup1 + (group2 > 0 ? 1 : 0); i++)
        {
            for (int block = 0; block < blocks; block++)
            {
                if (i < dataBlocks[block].Length)
                {
                    result[index++] = dataBlocks[block][i];
                }
            }
        }
        for (int i = 0; i < ecPerBlock; i++)
        {
            for (int block = 0; block < blocks; block++)
            {
                result[index++] = ecBlocks[block][i];
            }
        }
        return result;
    }

    static void Append(List<bool> bits, int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    static byte ReadByte(List<bool> bits, int index)
    {
        int value = 0;
        for (int i = 0; i < 8; i++)
        {
            value = (value << 1) | (bits[index * 8 + i] ? 1 : 0);
        }
        return (byte)value;
    }

    // GF(256) 上以 0x11D 为模的乘法，配 RS 生成多项式做除法取余
    static byte GfMultiply(byte x, byte y)
    {
        int result = 0;
        for (int i = 7; i >= 0; i--)
        {
            result = (result << 1) ^ ((result >> 7) * 0x11D);
            result ^= ((y >> i) & 1) * x;
        }
        return (byte)result;
    }

    static byte[] ReedSolomon(byte[] data, int ecCount)
    {
        byte[] divisor = new byte[ecCount];
        divisor[ecCount - 1] = 1;
        byte root = 1;
        for (int i = 0; i < ecCount; i++)
        {
            for (int j = 0; j < ecCount; j++)
            {
                divisor[j] = (byte)(GfMultiply(divisor[j], root) ^ (j + 1 < ecCount ? divisor[j + 1] : 0));
            }
            root = GfMultiply(root, 2);
        }

        byte[] remainder = new byte[ecCount];
        foreach (byte value in data)
        {
            byte factor = (byte)(value ^ remainder[0]);
            Array.Copy(remainder, 1, remainder, 0, ecCount - 1);
            remainder[ecCount - 1] = 0;
            for (int i = 0; i < ecCount; i++)
            {
                remainder[i] ^= GfMultiply(divisor[i], factor);
            }
        }
        return remainder;
    }

    static void DrawFunctionPatterns(bool[,] modules, bool[,] reserved, int version)
    {
        int size = modules.GetLength(0);
        int[][] corners = [[0, 0], [0, size - 7], [size - 7, 0]];
        foreach (int[] corner in corners)
        {
            for (int row = -1; row <= 7; row++)
            {
                for (int col = -1; col <= 7; col++)
                {
                    int r = corner[0] + row;
                    int c = corner[1] + col;
                    if (r < 0 || r >= size || c < 0 || c >= size)
                    {
                        continue;
                    }
                    bool dark = (row >= 0 && row <= 6 && (col == 0 || col == 6))
                        || (col >= 0 && col <= 6 && (row == 0 || row == 6))
                        || (row >= 2 && row <= 4 && col >= 2 && col <= 4);
                    Set(modules, reserved, r, c, dark);
                }
            }
        }

        for (int i = 8; i < size - 8; i++)
        {
            Set(modules, reserved, i, 6, i % 2 == 0);
            Set(modules, reserved, 6, i, i % 2 == 0);
        }

        foreach ((int row, int col) in AlignmentPositions(version))
        {
            for (int r = -2; r <= 2; r++)
            {
                for (int c = -2; c <= 2; c++)
                {
                    Set(modules, reserved, row + r, col + c,
                        r == -2 || r == 2 || c == -2 || c == 2 || (r == 0 && c == 0));
                }
            }
        }

        // 先占位格式信息，避免数据写到这些格子上；掩码定下来后再写真实值
        DrawFormatInfo(modules, reserved, 0);
        if (version >= 7)
        {
            DrawVersionInfo(modules, reserved, version);
        }
        Set(modules, reserved, size - 8, 8, true);
    }

    static List<(int Row, int Col)> AlignmentPositions(int version)
    {
        List<(int Row, int Col)> result = new();
        if (version == 1)
        {
            return result;
        }
        int count = version / 7 + 2;
        int size = version * 4 + 17;
        int step = size == 145 ? 26 : (int)Math.Ceiling((size - 13) / (2.0 * count - 2)) * 2;
        List<int> positions = new() { size - 7 };
        for (int i = 1; i < count - 1; i++)
        {
            positions.Add(positions[i - 1] - step);
        }
        positions.Add(6);
        positions.Reverse();

        for (int i = 0; i < count; i++)
        {
            for (int j = 0; j < count; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == count - 1) || (i == count - 1 && j == 0))
                {
                    continue;
                }
                result.Add((positions[i], positions[j]));
            }
        }
        return result;
    }

    static void DrawData(bool[,] modules, bool[,] reserved, byte[] data)
    {
        int size = modules.GetLength(0);
        int row = size - 1;
        int direction = -1;
        int bitIndex = 7;
        int byteIndex = 0;
        for (int col = size - 1; col > 0; col -= 2)
        {
            if (col == 6)
            {
                col--;
            }
            while (true)
            {
                for (int offset = 0; offset < 2; offset++)
                {
                    int c = col - offset;
                    if (reserved[row, c])
                    {
                        continue;
                    }
                    modules[row, c] = byteIndex < data.Length && ((data[byteIndex] >> bitIndex) & 1) != 0;
                    bitIndex--;
                    if (bitIndex < 0)
                    {
                        bitIndex = 7;
                        byteIndex++;
                    }
                }
                row += direction;
                if (row < 0 || row >= size)
                {
                    row -= direction;
                    direction = -direction;
                    break;
                }
            }
        }
    }

    static int ChooseMask(bool[,] modules, bool[,] reserved)
    {
        int best = 0;
        int lowest = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            DrawFormatInfo(modules, reserved, mask);
            ApplyMask(modules, reserved, mask);
            int penalty = Penalty(modules);
            ApplyMask(modules, reserved, mask);
            if (penalty < lowest)
            {
                lowest = penalty;
                best = mask;
            }
        }
        return best;
    }

    static bool MaskAt(int mask, int row, int col) => mask switch {
        0 => (row + col) % 2 == 0,
        1 => row % 2 == 0,
        2 => col % 3 == 0,
        3 => (row + col) % 3 == 0,
        4 => (row / 2 + col / 3) % 2 == 0,
        5 => row * col % 2 + row * col % 3 == 0,
        6 => (row * col % 2 + row * col % 3) % 2 == 0,
        _ => (row * col % 3 + (row + col) % 2) % 2 == 0
    };

    static void ApplyMask(bool[,] modules, bool[,] reserved, int mask)
    {
        int size = modules.GetLength(0);
        for (int row = 0; row < size; row++)
        {
            for (int col = 0; col < size; col++)
            {
                if (reserved[row, col] == false && MaskAt(mask, row, col))
                {
                    modules[row, col] = modules[row, col] == false;
                }
            }
        }
    }

    static int Penalty(bool[,] modules)
    {
        int size = modules.GetLength(0);
        int points = 0;

        for (int row = 0; row < size; row++)
        {
            int runRow = 0;
            int runCol = 0;
            bool? lastRow = null;
            bool? lastCol = null;
            for (int col = 0; col < size; col++)
            {
                bool inRow = modules[row, col];
                if (inRow == lastRow)
                {
                    runRow++;
                }
                else
                {
                    if (runRow >= 5)
                    {
                        points += 3 + (runRow - 5);
                    }
                    lastRow = inRow;
                    runRow = 1;
                }

                bool inCol = modules[col, row];
                if (inCol == lastCol)
                {
                    runCol++;
                }
                else
                {
                    if (runCol >= 5)
                    {
                        points += 3 + (runCol - 5);
                    }
                    lastCol = inCol;
                    runCol = 1;
                }
            }
            if (runRow >= 5)
            {
                points += 3 + (runRow - 5);
            }
            if (runCol >= 5)
            {
                points += 3 + (runCol - 5);
            }
        }

        for (int row = 0; row < size - 1; row++)
        {
            for (int col = 0; col < size - 1; col++)
            {
                bool value = modules[row, col];
                if (value == modules[row, col + 1] && value == modules[row + 1, col] && value == modules[row + 1, col + 1])
                {
                    points += 3;
                }
            }
        }

        for (int row = 0; row < size; row++)
        {
            int bitsRow = 0;
            int bitsCol = 0;
            for (int col = 0; col < size; col++)
            {
                bitsRow = ((bitsRow << 1) & 0x7FF) | (modules[row, col] ? 1 : 0);
                if (col >= 10 && (bitsRow == 0x5D0 || bitsRow == 0x05D))
                {
                    points += 40;
                }
                bitsCol = ((bitsCol << 1) & 0x7FF) | (modules[col, row] ? 1 : 0);
                if (col >= 10 && (bitsCol == 0x5D0 || bitsCol == 0x05D))
                {
                    points += 40;
                }
            }
        }

        int dark = 0;
        foreach (bool value in modules)
        {
            if (value)
            {
                dark++;
            }
        }
        points += Math.Abs((int)Math.Ceiling(dark * 100.0 / (size * size) / 5) - 10) * 10;
        return points;
    }

    static void DrawFormatInfo(bool[,] modules, bool[,] reserved, int mask)
    {
        int size = modules.GetLength(0);
        int bits = FormatBits(mask);
        for (int i = 0; i < 15; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            if (i < 6)
            {
                Set(modules, reserved, i, 8, dark);
            }
            else if (i < 8)
            {
                Set(modules, reserved, i + 1, 8, dark);
            }
            else
            {
                Set(modules, reserved, size - 15 + i, 8, dark);
            }

            if (i < 8)
            {
                Set(modules, reserved, 8, size - i - 1, dark);
            }
            else if (i < 9)
            {
                Set(modules, reserved, 8, 15 - i, dark);
            }
            else
            {
                Set(modules, reserved, 8, 15 - i - 1, dark);
            }
        }
        Set(modules, reserved, size - 8, 8, true);
    }

    static int FormatBits(int mask)
    {
        int data = mask; // 纠错级别 M 的两位是 00，只剩 3 位掩码编号
        int remainder = data << 10;
        while (BchDigit(remainder) >= 11)
        {
            remainder ^= 0x537 << (BchDigit(remainder) - 11);
        }
        return ((data << 10) | remainder) ^ 0x5412;
    }

    static void DrawVersionInfo(bool[,] modules, bool[,] reserved, int version)
    {
        int size = modules.GetLength(0);
        int bits = VersionBits(version);
        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int row = i / 3;
            int col = i % 3 + size - 11;
            Set(modules, reserved, row, col, dark);
            Set(modules, reserved, col, row, dark);
        }
    }

    static int VersionBits(int version)
    {
        int remainder = version << 12;
        while (BchDigit(remainder) >= 13)
        {
            remainder ^= 0x1F25 << (BchDigit(remainder) - 13);
        }
        return (version << 12) | remainder;
    }

    static int BchDigit(int value)
    {
        int digit = 0;
        while (value != 0)
        {
            digit++;
            value >>= 1;
        }
        return digit;
    }

    static void Set(bool[,] modules, bool[,] reserved, int row, int col, bool dark)
    {
        modules[row, col] = dark;
        reserved[row, col] = true;
    }
}
