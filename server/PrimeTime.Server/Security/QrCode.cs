using System.Text;

namespace PrimeTime.Server.Security;

/// <summary>
/// Makes QR codes for short text, so the website can show the two-factor setup code without loading
/// anything from elsewhere. Byte mode with medium error correction (ISO/IEC 18004), which every phone
/// camera and authenticator app reads.
/// </summary>
public sealed class QrCode
{
    private const int MinVersion = 1;
    private const int MaxVersion = 40;

    // Error correction level M, per version (index 0 unused): codewords per block, and number of blocks.
    private static readonly int[] EccPerBlock =
    [
        -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26,
        26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28,
    ];

    private static readonly int[] EccBlocks =
    [
        -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
        17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49,
    ];

    // The two bits that stand for level M in the format information.
    private const int EccFormatBits = 0;

    private readonly bool[,] _modules;
    private readonly bool[,] _reserved;

    public int Size { get; }

    private QrCode(int version)
    {
        Size = version * 4 + 17;
        _modules = new bool[Size, Size];
        _reserved = new bool[Size, Size];
    }

    /// <summary>Whether the module at column <paramref name="x"/>, row <paramref name="y"/> is dark.</summary>
    public bool IsDark(int x, int y) => _modules[y, x];

    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var version = MinVersion;
        for (; version <= MaxVersion; version++)
        {
            if (HeaderBits(version) + data.Length * 8 <= DataCodewords(version) * 8)
            {
                break;
            }
        }

        if (version > MaxVersion)
        {
            throw new ArgumentException("Too long for a QR code.", nameof(text));
        }

        var qr = new QrCode(version);
        qr.DrawFunctionPatterns(version);
        qr.DrawCodewords(AddErrorCorrection(version, DataBytes(version, data)));

        // Each mask is drawn over the data and scored; the one that reads most reliably is kept.
        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            qr.ApplyMask(mask);
            qr.DrawFormatBits(mask);
            var penalty = qr.Penalty();
            if (penalty < bestPenalty)
            {
                bestMask = mask;
                bestPenalty = penalty;
            }

            qr.ApplyMask(mask); // Masking twice undoes it.
        }

        qr.ApplyMask(bestMask);
        qr.DrawFormatBits(bestMask);
        return qr;
    }

    /// <summary>An SVG path that draws every dark module as a 1×1 square, for a viewBox of 0 0 Size Size.</summary>
    public string ToSvgPath()
    {
        var path = new StringBuilder();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (_modules[y, x])
                {
                    path.Append('M').Append(x).Append(' ').Append(y).Append("h1v1h-1z");
                }
            }
        }

        return path.ToString();
    }

    // ---- Data ----------------------------------------------------------------------------------

    // Mode indicator (4 bits) and character count: 8 bits up to version 9, 16 after.
    private static int HeaderBits(int version) => 4 + (version <= 9 ? 8 : 16);

    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var alignments = version / 7 + 2;
            result -= (25 * alignments - 10) * alignments - 55;
            if (version >= 7)
            {
                result -= 36;
            }
        }

        return result;
    }

    private static int DataCodewords(int version) =>
        RawDataModules(version) / 8 - EccPerBlock[version] * EccBlocks[version];

    private static byte[] DataBytes(int version, byte[] data)
    {
        var bits = new List<bool>();
        void Append(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        Append(0b0100, 4);
        Append(data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data)
        {
            Append(b, 8);
        }

        var capacity = DataCodewords(version) * 8;
        Append(0, Math.Min(4, capacity - bits.Count)); // Terminator.
        Append(0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11)
        {
            Append(pad, 8);
        }

        var result = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                result[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return result;
    }

    /// <summary>Splits the data into blocks, adds Reed–Solomon codewords to each, and interleaves them.</summary>
    private static byte[] AddErrorCorrection(int version, byte[] data)
    {
        var blockCount = EccBlocks[version];
        var eccLength = EccPerBlock[version];
        var rawCodewords = RawDataModules(version) / 8;
        var shortBlocks = blockCount - rawCodewords % blockCount;
        var shortBlockLength = rawCodewords / blockCount;

        var divisor = ReedSolomonDivisor(eccLength);
        var blocks = new List<byte[]>();
        for (int i = 0, offset = 0; i < blockCount; i++)
        {
            var dataLength = shortBlockLength - eccLength + (i < shortBlocks ? 0 : 1);
            var blockData = data.AsSpan(offset, dataLength).ToArray();
            offset += dataLength;
            var ecc = ReedSolomonRemainder(blockData, divisor);

            // Short blocks get a placeholder byte so every block lines up when interleaving.
            var block = new byte[shortBlockLength + 1];
            blockData.CopyTo(block, 0);
            ecc.CopyTo(block, block.Length - eccLength);
            blocks.Add(block);
        }

        var result = new List<byte>(rawCodewords);
        for (var i = 0; i <= shortBlockLength; i++)
        {
            for (var j = 0; j < blocks.Count; j++)
            {
                if (i != shortBlockLength - eccLength || j >= shortBlocks)
                {
                    result.Add(blocks[j][i]);
                }
            }
        }

        return result.ToArray();
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = Multiply(root, 0x02);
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
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= Multiply(divisor[i], factor);
            }
        }

        return result;
    }

    // Multiplication in GF(2^8) with the QR code's polynomial, x^8 + x^4 + x^3 + x^2 + 1.
    private static byte Multiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    // ---- Layout --------------------------------------------------------------------------------

    private void SetFunction(int x, int y, bool dark)
    {
        _modules[y, x] = dark;
        _reserved[y, x] = true;
    }

    private void DrawFunctionPatterns(int version)
    {
        for (var i = 0; i < Size; i++)
        {
            SetFunction(6, i, i % 2 == 0);
            SetFunction(i, 6, i % 2 == 0);
        }

        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var positions = AlignmentPositions(version);
        for (var i = 0; i < positions.Length; i++)
        {
            for (var j = 0; j < positions.Length; j++)
            {
                // Not where they'd overlap a finder.
                var corner = (i == 0 && j == 0) || (i == 0 && j == positions.Length - 1) ||
                             (i == positions.Length - 1 && j == 0);
                if (!corner)
                {
                    DrawAlignment(positions[i], positions[j]);
                }
            }
        }

        DrawFormatBits(0); // Reserves the area; drawn for real once the mask is chosen.
        DrawVersion(version);
    }

    private void DrawFinder(int centerX, int centerY)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                int x = centerX + dx, y = centerY + dy;
                if (x < 0 || x >= Size || y < 0 || y >= Size)
                {
                    continue;
                }

                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(x, y, distance != 2 && distance != 4);
            }
        }
    }

    private void DrawAlignment(int centerX, int centerY)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                SetFunction(centerX + dx, centerY + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }
    }

    private static int[] AlignmentPositions(int version)
    {
        if (version == 1)
        {
            return [];
        }

        var count = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var size = version * 4 + 17;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = size - 7; i >= 1; i--, position -= step)
        {
            result[i] = position;
        }

        return result;
    }

    private void DrawFormatBits(int mask)
    {
        var data = (EccFormatBits << 3) | mask;
        var remainder = data;
        for (var i = 0; i < 10; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        }

        var bits = ((data << 10) | remainder) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        // Next to the top-left finder.
        for (var i = 0; i <= 5; i++)
        {
            SetFunction(8, i, Bit(i));
        }

        SetFunction(8, 7, Bit(6));
        SetFunction(8, 8, Bit(7));
        SetFunction(7, 8, Bit(8));
        for (var i = 9; i < 15; i++)
        {
            SetFunction(14 - i, 8, Bit(i));
        }

        // The copy by the other two finders.
        for (var i = 0; i < 8; i++)
        {
            SetFunction(Size - 1 - i, 8, Bit(i));
        }

        for (var i = 8; i < 15; i++)
        {
            SetFunction(8, Size - 15 + i, Bit(i));
        }

        SetFunction(8, Size - 8, true); // Always dark.
    }

    private void DrawVersion(int version)
    {
        if (version < 7)
        {
            return;
        }

        var remainder = version;
        for (var i = 0; i < 12; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
        }

        var bits = (version << 12) | remainder;
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            SetFunction(a, b, dark);
            SetFunction(b, a, dark);
        }
    }

    /// <summary>Fills the data area in the standard zigzag, two columns at a time from the bottom right.</summary>
    private void DrawCodewords(byte[] codewords)
    {
        var bit = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5; // Skip the vertical timing pattern.
            }

            for (var vertical = 0; vertical < Size; vertical++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vertical : vertical;
                    if (!_reserved[y, x] && bit < codewords.Length * 8)
                    {
                        _modules[y, x] = ((codewords[bit >> 3] >> (7 - (bit & 7))) & 1) != 0;
                        bit++;
                    }
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var flip = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (flip && !_reserved[y, x])
                {
                    _modules[y, x] = !_modules[y, x];
                }
            }
        }
    }

    /// <summary>
    /// Scores how hard the code is to read: long runs of one color, 2×2 blocks, finder-like patterns, and
    /// an uneven balance of dark and light. Lower is better.
    /// </summary>
    private int Penalty()
    {
        var penalty = 0;

        for (var line = 0; line < Size; line++)
        {
            penalty += LinePenalty(i => _modules[line, i]);
            penalty += LinePenalty(i => _modules[i, line]);
        }

        for (var y = 0; y < Size - 1; y++)
        {
            for (var x = 0; x < Size - 1; x++)
            {
                var color = _modules[y, x];
                if (color == _modules[y, x + 1] && color == _modules[y + 1, x] && color == _modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        var dark = 0;
        foreach (var module in _modules)
        {
            if (module)
            {
                dark++;
            }
        }

        var total = Size * Size;
        var k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        penalty += Math.Max(k, 0) * 10;
        return penalty;
    }

    private int LinePenalty(Func<int, bool> module)
    {
        var penalty = 0;
        var run = 0;
        var previous = false;
        for (var i = 0; i < Size; i++)
        {
            var color = module(i);
            if (i > 0 && color == previous)
            {
                run++;
            }
            else
            {
                if (run >= 5)
                {
                    penalty += run - 2;
                }

                run = 1;
                previous = color;
            }

            // Dark-light-dark-dark-dark-light-dark with four light modules on one side looks like a finder.
            if (i >= 10)
            {
                if (Matches(module, i - 10, "00001011101") || Matches(module, i - 10, "10111010000"))
                {
                    penalty += 40;
                }
            }
        }

        if (run >= 5)
        {
            penalty += run - 2;
        }

        return penalty;
    }

    private static bool Matches(Func<int, bool> module, int start, string pattern)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            if (module(start + i) != (pattern[i] == '1'))
            {
                return false;
            }
        }

        return true;
    }
}
