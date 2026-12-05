using System.Text;

namespace Blazorly.Harness.Web.Services;

/// <summary>
/// Dependency-free ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level L, Versions 1–10,
/// up to 271 UTF-8 bytes). Produces crisp SVG markup for the web/desktop UI and compact
/// UTF-8 half-block art (<c>▀▄█ </c>) for <c>blazorly pair</c> / <c>blazorly up</c> in terminals.
/// </summary>
public static class QrCodeGenerator
{
    private static readonly int[][] AlignmentCenters =
    [
        [],
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50],
    ];

    // ECC Level L: (eccCodewordsPerBlock, numErrorCorrectionBlocks) for versions 1..10.
    private static readonly (int EccPerBlock, int NumBlocks)[] EccLevelL =
    [
        (0, 0),
        (7, 1),
        (10, 1),
        (15, 1),
        (20, 1),
        (26, 1),
        (18, 2),
        (20, 2),
        (24, 2),
        (30, 2),
        (18, 4),
    ];

    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var payload = Encoding.UTF8.GetBytes(text);

        var version = SelectVersion(payload.Length);
        var size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(version, modules, isFunction);

        var totalCodewords = CountRawDataModules(isFunction) / 8;
        var (eccPerBlock, numBlocks) = EccLevelL[version];
        var dataCodewordsCount = totalCodewords - eccPerBlock * numBlocks;

        var dataCodewords = BuildDataCodewords(payload, version, dataCodewordsCount);
        var allCodewords = AddErrorCorrectionAndInterleave(dataCodewords, version, totalCodewords);
        DrawCodewords(allCodewords, modules, isFunction);

        // Select best mask (0..7) with lowest penalty score.
        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask, modules, isFunction);
            DrawFormatBits(mask, modules, isFunction);
            var penalty = ComputePenalty(modules);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
            ApplyMask(mask, modules, isFunction); // revert XOR mask
        }

        ApplyMask(bestMask, modules, isFunction);
        DrawFormatBits(bestMask, modules, isFunction);
        return modules;
    }

    public static string ToSvg(string text, int border = 2)
    {
        var matrix = Encode(text);
        var size = matrix.GetLength(0);
        var viewSize = size + border * 2;
        var sb = new StringBuilder(capacity: size * size * 8);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {viewSize} {viewSize}\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR Code\">");
        sb.Append($"<rect width=\"{viewSize}\" height=\"{viewSize}\" fill=\"#ffffff\"/>");
        sb.Append("<path fill=\"#0a0a0a\" d=\"");
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (matrix[y, x])
                    sb.Append($"M{x + border},{y + border}h1v1h-1z");
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    /// <summary>
    /// Renders a scannable terminal QR code using Unicode upper/lower half-blocks (2 vertical
    /// modules per character cell) with a light background quiet zone.
    /// </summary>
    public static string ToTerminal(string text, int border = 2)
    {
        var matrix = Encode(text);
        var size = matrix.GetLength(0);
        var total = size + border * 2;
        var sb = new StringBuilder();

        bool GetDark(int row, int col)
        {
            var y = row - border;
            var x = col - border;
            return y >= 0 && y < size && x >= 0 && x < size && matrix[y, x];
        }

        // Inverted palette works cleanly on dark terminals (white quiet-zone = full block, dark module = space)
        // OR standard black-on-white via ANSI; Unicode blocks where quiet-zone = '█' (white pixel on dark terminal)
        // scans reliably on both iOS Camera and Android regardless of terminal theme when ANSI colors are set.
        for (var r = 0; r < total; r += 2)
        {
            sb.Append("  \x1b[30;47m"); // black foreground on white background
            for (var c = 0; c < total; c++)
            {
                var top = GetDark(r, c);
                var bottom = r + 1 < total && GetDark(r + 1, c);
                sb.Append((top, bottom) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    (false, false) => ' ',
                });
            }
            sb.AppendLine("\x1b[0m");
        }
        return sb.ToString();
    }

    private static int SelectVersion(int byteLength)
    {
        for (var v = 1; v <= 10; v++)
        {
            var size = v * 4 + 17;
            var dummyModules = new bool[size, size];
            var dummyFunc = new bool[size, size];
            DrawFunctionPatterns(v, dummyModules, dummyFunc);
            var totalCodewords = CountRawDataModules(dummyFunc) / 8;
            var (eccPerBlock, numBlocks) = EccLevelL[v];
            var dataCapacityBits = (totalCodewords - eccPerBlock * numBlocks) * 8;
            var lengthBits = v <= 9 ? 8 : 16;
            if (4 + lengthBits + byteLength * 8 <= dataCapacityBits)
                return v;
        }
        throw new ArgumentException($"QR payload too long ({byteLength} bytes; max 271 bytes).", nameof(byteLength));
    }

    private static byte[] BuildDataCodewords(byte[] payload, int version, int dataCodewordsCount)
    {
        var capacityBits = dataCodewordsCount * 8;
        var bits = new List<bool>(capacityBits);

        AppendBits(0b0100, 4, bits); // Byte mode indicator
        AppendBits(payload.Length, version <= 9 ? 8 : 16, bits);
        foreach (var b in payload)
            AppendBits(b, 8, bits);

        var terminator = Math.Min(4, capacityBits - bits.Count);
        AppendBits(0, terminator, bits);
        while (bits.Count % 8 != 0)
            bits.Add(false);

        byte[] padBytes = [0xEC, 0x11];
        var padIdx = 0;
        while (bits.Count < capacityBits)
        {
            AppendBits(padBytes[padIdx % 2], 8, bits);
            padIdx++;
        }

        var result = new byte[dataCodewordsCount];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
                result[i >> 3] |= (byte)(1 << (7 - (i & 7)));
        }
        return result;
    }

    private static byte[] AddErrorCorrectionAndInterleave(byte[] data, int version, int totalCodewords)
    {
        var (eccPerBlock, numBlocks) = EccLevelL[version];
        var numShortBlocks = numBlocks - (totalCodewords % numBlocks);
        var shortBlockLen = totalCodewords / numBlocks;
        var shortDataLen = shortBlockLen - eccPerBlock;

        var generator = ReedSolomonGenerator(eccPerBlock);
        var blocks = new List<(byte[] Data, byte[] Ecc)>(numBlocks);
        var offset = 0;
        for (var i = 0; i < numBlocks; i++)
        {
            var dataLen = shortDataLen + (i < numShortBlocks ? 0 : 1);
            var blockData = data.AsSpan(offset, dataLen).ToArray();
            offset += dataLen;
            var ecc = ReedSolomonRemainder(blockData, generator);
            blocks.Add((blockData, ecc));
        }

        var result = new byte[totalCodewords];
        var pos = 0;
        var maxDataLen = shortDataLen + (numShortBlocks < numBlocks ? 1 : 0);
        for (var i = 0; i < maxDataLen; i++)
        {
            foreach (var (blockData, _) in blocks)
            {
                if (i < blockData.Length)
                    result[pos++] = blockData[i];
            }
        }
        for (var i = 0; i < eccPerBlock; i++)
        {
            foreach (var (_, ecc) in blocks)
                result[pos++] = ecc[i];
        }
        return result;
    }

    private static void DrawFunctionPatterns(int version, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);

        // Timing patterns
        for (var i = 0; i < size; i++)
        {
            SetFunctionModule(6, i, i % 2 == 0, modules, isFunction);
            SetFunctionModule(i, 6, i % 2 == 0, modules, isFunction);
        }

        // 3 Finder patterns + separators
        DrawFinderPattern(3, 3, modules, isFunction);
        DrawFinderPattern(size - 4, 3, modules, isFunction);
        DrawFinderPattern(3, size - 4, modules, isFunction);

        // Alignment patterns
        var align = AlignmentCenters[version];
        for (var i = 0; i < align.Length; i++)
        {
            for (var j = 0; j < align.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == align.Length - 1) || (i == align.Length - 1 && j == 0))
                    continue;
                DrawAlignmentPattern(align[i], align[j], modules, isFunction);
            }
        }

        // Reserve format bits + dark module
        DrawFormatBits(0, modules, isFunction);

        // Version info (v7..10)
        if (version >= 7)
            DrawVersionInfo(version, modules, isFunction);
    }

    private static void DrawFinderPattern(int cx, int cy, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var x = cx + dx;
                var y = cy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size) continue;
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunctionModule(y, x, dist != 2 && dist != 4, modules, isFunction);
            }
        }
    }

    private static void DrawAlignmentPattern(int cx, int cy, bool[,] modules, bool[,] isFunction)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunctionModule(cy + dy, cx + dx, dist != 1, modules, isFunction);
            }
        }
    }

    private static void DrawFormatBits(int mask, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);
        // ECC Level L format indicator = 01
        var data = (0b01 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;

        // First copy around top-left
        for (var i = 0; i <= 5; i++) SetFunctionModule(i, 8, GetBit(bits, i), modules, isFunction);
        SetFunctionModule(7, 8, GetBit(bits, 6), modules, isFunction);
        SetFunctionModule(8, 8, GetBit(bits, 7), modules, isFunction);
        SetFunctionModule(8, 7, GetBit(bits, 8), modules, isFunction);
        for (var i = 9; i < 15; i++) SetFunctionModule(8, 14 - i, GetBit(bits, i), modules, isFunction);

        // Second copy around top-right & bottom-left
        for (var i = 0; i < 8; i++) SetFunctionModule(8, size - 1 - i, GetBit(bits, i), modules, isFunction);
        for (var i = 8; i < 15; i++) SetFunctionModule(size - 15 + i, 8, GetBit(bits, i), modules, isFunction);
        SetFunctionModule(size - 8, 8, true, modules, isFunction); // Always-dark module
    }

    private static void DrawVersionInfo(int version, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);
        var rem = version;
        for (var i = 0; i < 12; i++)
            rem = (rem << 1) ^ (((rem >> 11) & 1) * 0x1F25);
        var bits = (version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var bit = GetBit(bits, i);
            var a = size - 11 + (i % 3);
            var b = i / 3;
            SetFunctionModule(b, a, bit, modules, isFunction);
            SetFunctionModule(a, b, bit, modules, isFunction);
        }
    }

    private static void DrawCodewords(byte[] codewords, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);
        var bitIdx = 0;
        var totalBits = codewords.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (!isFunction[y, x] && bitIdx < totalBits)
                    {
                        modules[y, x] = GetBit(codewords[bitIdx >> 3], 7 - (bitIdx & 7));
                        bitIdx++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(int mask, bool[,] modules, bool[,] isFunction)
    {
        var size = modules.GetLength(0);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFunction[y, x]) continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (y / 2 + x / 3) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false,
                };
                if (invert) modules[y, x] = !modules[y, x];
            }
        }
    }

    private static int ComputePenalty(bool[,] modules)
    {
        var size = modules.GetLength(0);
        var penalty = 0;

        // Adjacent runs in rows & columns
        for (var y = 0; y < size; y++)
        {
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (modules[y, x] == modules[y, x - 1]) runLen++;
                else { if (runLen >= 5) penalty += 3 + (runLen - 5); runLen = 1; }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }
        for (var x = 0; x < size; x++)
        {
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (modules[y, x] == modules[y - 1, x]) runLen++;
                else { if (runLen >= 5) penalty += 3 + (runLen - 5); runLen = 1; }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        // 2x2 blocks
        var darkCount = 0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (modules[y, x]) darkCount++;
                if (y < size - 1 && x < size - 1)
                {
                    var c = modules[y, x];
                    if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1])
                        penalty += 3;
                }
            }
        }

        var total = size * size;
        var k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;
        return penalty;
    }

    private static void SetFunctionModule(int y, int x, bool dark, bool[,] modules, bool[,] isFunction)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static int CountRawDataModules(bool[,] isFunction)
    {
        var size = isFunction.GetLength(0);
        var count = 0;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (!isFunction[y, x]) count++;
        return count;
    }

    private static void AppendBits(int val, int len, List<bool> bits)
    {
        for (var i = len - 1; i >= 0; i--)
            bits.Add(((val >> i) & 1) != 0);
    }

    private static bool GetBit(int x, int i) => ((x >> i) & 1) != 0;

    private static byte[] ReedSolomonGenerator(int degree)
    {
        var result = new byte[degree];
        result[^1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < divisor.Length; i++)
                result[i] ^= GfMultiply(divisor[i], factor);
        }
        return result;
    }

    private static byte GfMultiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }
}
