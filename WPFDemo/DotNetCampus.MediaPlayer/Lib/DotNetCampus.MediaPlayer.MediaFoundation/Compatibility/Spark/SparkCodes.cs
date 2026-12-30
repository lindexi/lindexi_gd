using System.IO;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

// ITU-T H.263 (01/2005), tables 7, 8, 12, 14 and 16. Codeword mappings
// checked against https://github.com/ruffle-rs/h263-rs/tree/master/h263/src/parser
// (block.rs and macroblock.rs). No Rust implementation is included.
//
// MIT License - Copyright (c) The Ruffle authors and h263-rs contributors
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.
internal static class SparkCodes
{
    // Four chroma patterns per macroblock type. Stuffing is the final entry.
    internal static readonly int[] Intra = Build("1 001 010 011 0001 000001 000010 000011 000000001");

    internal static readonly int[] Predicted = Build
    (
        "1 0011 0010 000101 011 0000111 0000110 000000101 " +
        "010 0000101 0000100 00000101 00011 00000100 00000011 0000011 " +
        "000100 000000100 000000011 000000010 00000000010 0000000001100 0000000001110 0000000001111 000000001"
    );

    internal static readonly int[] Luma = Build
        ("0011 00101 00100 1001 00011 0111 000010 1011 00010 000011 0101 1010 0100 1000 0110 11");

    internal static readonly int[] Motion = Build
    (
        "1 01 001 0001 000011 0000101 0000100 0000011 000001011 000001010 000001001 " +
        "0000010001 0000010000 0000001111 0000001110 0000001101 0000001100 0000001011 0000001010 " +
        "0000001001 0000001000 0000000111 0000000110 0000000101 0000000100 00000000111 00000000110 " +
        "00000000101 00000000100 00000000011 00000000010 000000000011 000000000010"
    );

    internal static readonly int[] Coefficients = BuildCoefficients();
    internal const int Escape = 1;

    private static int[] BuildCoefficients()
    {
        // Group by LAST, then RUN. Within each group LEVEL starts at 1.
        int[] table = new int[8192];
        AddRuns
        (
            0, [
                "10 1111 010101 0010111 00011111 000100101 000100100 0000100001 0000100000 00000000111 00000000110 00000100000",
                "110 010100 00011110 0000001111 00000100001 000001010000",
                "1110 00011101 0000001110 000001010001", "01101 000100011 0000001101",
                "01100 000100010 000001010010", "01011 0000001100 000001010011", "010011 0000001011 000001010100",
                "010010 0000001010", "010001 0000001001", "010000 0000001000", "0010110 000001010101",
                "0010101", "0010100", "00011100", "00011011", "000100001", "000100000", "000011111",
                "000011110", "000011101", "000011100", "000011011", "000011010", "00000100010", "00000100011",
                "000001010110", "000001010111"
            ]
        );
        AddRuns
        (
            1, [
                "0111 000011001 00000000101", "001111 00000000100", "001110", "001101", "001100",
                "0010011", "0010010", "0010001", "0010000", "00011010", "00011001", "00011000", "00010111",
                "00010110", "00010101", "00010100", "00010011", "000011000", "000010111", "000010110",
                "000010101", "000010100", "000010011", "000010010", "000010001", "0000000111", "0000000110",
                "0000000101", "0000000100", "00000100100", "00000100101", "00000100110", "00000100111",
                "000001011000", "000001011001", "000001011010", "000001011011", "000001011100", "000001011101",
                "000001011110", "000001011111"
            ]
        );
        Insert(table, "0000011", Escape);
        return table;

        void AddRuns(int last, string[] groups)
        {
            for (int run = 0; run < groups.Length; run++)
            {
                int level = 0;
                foreach (string word in groups[run].Split(' '))
                {
                    Insert(table, word, (last << 10) | (++level << 6) | run);
                }
            }
        }
    }

    private static int[] Build(string words)
    {
        string[] codes = words.Split(' ');
        int[] table = new int[2 << codes.Max(c => c.Length)];
        for (int i = 0; i < codes.Length; i++)
        {
            Insert(table, codes[i], i);
        }

        return table;
    }

    // Leading sentinel bit preserves zero prefixes. Positive = branch, negative = leaf.
    private static void Insert(int[] table, string word, int value)
    {
        int node = 1;
        foreach (char bit in word)
        {
            if (table[node] < 0)
            {
                throw new InvalidOperationException(word);
            }

            table[node] = 1;
            node = node * 2 + (bit - '0');
        }

        if (table[node] != 0)
        {
            throw new InvalidOperationException(word);
        }

        table[node] = ~value;
    }
}

internal ref struct SparkBits(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> packet = data;
    private int _offset;
    internal long Remaining => packet.Length * 8L - _offset;

    internal int Read(int count)
    {
        if (Remaining < count || _offset > int.MaxValue - count)
        {
            throw new InvalidDataException("FLV1 数据截断或包过大。");
        }

        int value = 0;
        while (count-- > 0)
        {
            value = (value << 1) | ((packet[_offset >> 3] >> (7 - (_offset & 7))) & 1);
            _offset++;
        }

        return value;
    }

    internal int Symbol(int[] table)
    {
        int node = 1;
        do
        {
            node = node * 2 + Read(1);
        } while (table[node] > 0);

        if (table[node] == 0)
        {
            throw new InvalidDataException("FLV1 变长码无效。");
        }

        return ~table[node];
    }
}
