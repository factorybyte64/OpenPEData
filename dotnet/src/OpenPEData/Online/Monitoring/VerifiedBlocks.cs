using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// Block versions whose measuring point POSITIONS were verified point by point against the TIA compiler's
/// debug information. A block version is identified by type, number and its complete code point list. For every
/// other block the code point model is unverified.
/// </summary>
internal static class VerifiedBlocks
{
    /// <summary>Block (type + number) → code points (hex, ascending) of the verified version.</summary>
    public static readonly IReadOnlyDictionary<string, string> CodePoints = new Dictionary<string, string>
    {
        ["FB1"] = "0 10 17 1E 24 2B 41 43 4A 53 5C 63 68 6A 6E 79 81 8A 92 A2 B2 B8 C1 C7 D0 F9 100 129 138 15B 167 170 177 180 198 1B0 1C8 1CF 1D8 1F0 208 220 227 230 248 260 278 27F 288 2A0 2B8 2D0 2D7 2E0 2F8 310 328 331 339 349 359 35F 368 36E 377 3A0 3A7 3D0 3DF 3E2 3EE 3F7 3FE 407 41F 437 44F 456 45F 477 48F 4A7 4AE 4B7 4CF 4E7 4FF 506 50F 527 53F 557 55E 567 57F 597 5AF 5B8 5C1 5D1 5E1 5E7 5F0 5F6 5FF 628 62F 658 667 66A 676 67F 686 690 6A9 6C2 6DB 6E2 6EC 705 71E 737 73E 748 761 77A 793 79B 7A5 7BE 7D7 7F0 7F8 802 81B 834 84D",
        ["FB2"] = "0 14 29 2E 33 41 4D 61 69 6B 71",
        ["FB3"] = "0 1F 29 33 35 3B 3D 4C 53 5D 61 69 6C 72 77 7D 7F 86 9A A0 A6 AC B2 B8 BB DB F8 10C 119 122 12F 137 13E",
        ["FB4"] = "0 5 35 36 44 48 78 79 87 8B 90 9A A4 A6 AC B6 BA C4 C6 CF DA DE E4 E6 F0 104 10C 112 118 11B 125 12A 12F 139 13E 14B 14E 163 168 178 17D 180 189 197 1AA 1BE 1CB 1D3 1D4 1D5 1F4 200 20E 20F 228 22D 239 245 24F 259 261 26B 275 27D 282 288 292",
        ["FB5"] = "0 7 23 29 2D 33 37 3D 3F 46 5A 60 66 6C 72 78 7F 82 89 9D A5 AB B1 B7 BD C0 D4 DC E2 E8 EE F4 FE 101 108 11C 124 12A 130 136 13C 146 149 15D 165 16B 171 177 17D 180 187 1A5 1AB 1B1 1B7 1BE 1C4 1CB 1CE 1D5 1E9 1EF 1F5 1FB 202 208 20E 211 21B",
        ["FB6"] = "0 8 12 1C 1E 24 2E 32 3C 3E 47 52 56 5C 5E 68 7C 84 8A 90 93 9D B1 B9 BF C5 CF D6 DC DF E6 FA 100 106 10C 116 11D 123 126 145 14D 150 158 15D 163 16A 170 177 17D 187 18E 195",
        ["FB7"] = "0 A F 1B 25 27 2D",
        ["FB8"] = "0 22 23 2B 2C 31 52 5A 5B 61 73 C7 C8",
        ["FB9"] = "0 1D 1E 1F 3D 3E 3F",
        ["FB10"] = "0 19 2A 3C 40 48 65 66 6E 6F 80 8A 94 9E A6 AD B4 D3 D9 E0 E7 101 107 111 118 11E 124 127 12D 130 139 13C 146 15A 161 16B 173 177 17F 1A3 1A4",
        ["FB11"] = "0 C 1E 27 41 4A 57 69 6E 77 94 95 9D 9E BB BC C4 C5 DA DF E4 F9",
        ["FB14"] = "0 12 17 20 27 30 33 39 3C 49 51",
        ["FB15"] = "0 A F 11 17 1A 22 2B 30 39 3C 42 45 4F 59 62 69 71 79",
        ["FB16"] = "0 15 2A 3F 44 49 51 66",
        ["FC1"] = "0 F 18 2F 49 52 5B 74 91 9C A7 B0 B6 BF C2 CA CD D9 F5 F8 101 104 10B 10E 116 11D 125 12D 131 139 141",
        ["FC2"] = "0 F 1E 32 3F 49 5A 87 88 96 97 AB B8 C2 CC DD",
        ["FC3"] = "0 F 14 1D 28 39 3F 4C 52 58 64 6A 6D 70 98 9F AB AF",
        ["FC4"] = "0 6 C 12 18 26 2F 34 46 4F 57 5A 63 66 71 7C 7F AC AD B9 BD C0 C6 C9 CC CF D2 E1 EA F9 108 123",
        ["FC5"] = "0 21 22",
        ["FC6"] = "0 9 28 2B 33 36 3F 45 50 70 7F 8C 98",
        ["FC7"] = "0 F 1A 1F 22 2B 33 35 3A 42",
        ["FC8"] = "0 8 E",
        ["FC9"] = "0 6 C 12",
        ["OB1"] = "0 10 24 25 26 2E 2F 30 5C 5D 65 66 7D 7E 86 AB AC AD BF D2 E6 FA 10E 121 134 148 151 156 15F 160 161 18B 18C 193 194 1B1 1B2 1B3 1D6 1D7 1D8 1FC 1FD 1FE 20C 20D 20E 240 241 242 256 257 264 27A 27B 27C 292 293 294",
    };

    /// <summary>True when this block version is one whose positions were verified against TIA.</summary>
    public static bool Contains(string type, int number, IEnumerable<uint> codePoints) =>
        CodePoints.TryGetValue($"{type}{number}", out var verified) &&
        verified == string.Join(" ", codePoints.OrderBy(c => c).Select(c => c.ToString("X")));
}
