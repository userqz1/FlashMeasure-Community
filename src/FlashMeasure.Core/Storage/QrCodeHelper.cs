using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FlashMeasure.Core;

/// <summary>
/// Pure managed C# ISO/IEC 18004 QR Code (Versions 1–6, Byte mode, ECC Level M/L) encoder,
/// inline SVG / PNG / BMP renderer, and program-payload extractor for reports and images.
/// </summary>
public static partial class QrCodeHelper
{
    public const string ProgramPayloadPrefix = "FMPROG:";

    private enum EccLevel
    {
        L = 0,
        M = 1
    }

    private readonly record struct QrSpec(
        int Version,
        EccLevel Ecc,
        int FormatEccBits,
        int TotalCodewords,
        int DataCodewords,
        int NumBlocks,
        int EcPerBlock)
    {
        public int Size => 17 + 4 * Version;
        public int DataPerBlock => DataCodewords / NumBlocks;
        public int MaxByteCapacity => (DataCodewords * 8 - 12) / 8;
    }

    // ISO/IEC 18004 Table 9 exact specs for Versions 1–6 (ECC M and ECC L)
    private static readonly QrSpec[] SpecsM =
    [
        new(1, EccLevel.M, 0b00, 26, 16, 1, 10),
        new(2, EccLevel.M, 0b00, 44, 28, 1, 16),
        new(3, EccLevel.M, 0b00, 70, 44, 1, 26),
        new(4, EccLevel.M, 0b00, 100, 64, 2, 18),
        new(5, EccLevel.M, 0b00, 134, 86, 2, 24),
        new(6, EccLevel.M, 0b00, 172, 108, 4, 16),
    ];

    private static readonly QrSpec[] SpecsL =
    [
        new(1, EccLevel.L, 0b01, 26, 19, 1, 7),
        new(2, EccLevel.L, 0b01, 44, 34, 1, 10),
        new(3, EccLevel.L, 0b01, 70, 55, 1, 15),
        new(4, EccLevel.L, 0b01, 100, 80, 1, 20),
        new(5, EccLevel.L, 0b01, 134, 108, 1, 26),
        new(6, EccLevel.L, 0b01, 172, 136, 2, 18),
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    static QrCodeHelper()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if (x >= 256) x ^= 0x11D;
        }
        for (var i = 255; i < 512; i++)
            GfExp[i] = GfExp[i - 255];
    }

    /// <summary>Builds a compact QR payload carrying the program name and optional filename hint.</summary>
    public static string BuildProgramPayload(string? programName, string? programPath = null)
    {
        var name = (programName ?? "").Trim();
        var fileName = !string.IsNullOrWhiteSpace(programPath) ? Path.GetFileName(programPath.Trim()) : "";
        if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(fileName))
            name = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrEmpty(name))
            name = "UnnamedProgram";

        var basePayload = ProgramPayloadPrefix + name;
        if (!string.IsNullOrEmpty(fileName) &&
            !string.Equals(Path.GetFileNameWithoutExtension(fileName), name, StringComparison.OrdinalIgnoreCase))
        {
            var withFile = basePayload + "|" + fileName;
            if (Encoding.UTF8.GetByteCount(withFile) <= 106)
                return withFile;
        }
        return TruncateUtf8(basePayload, 130);
    }

    /// <summary>Parses a decoded program QR payload into program name and optional file/path hint.</summary>
    public static bool TryParseProgramPayload(string? payload, out string programName, out string? fileHint)
    {
        programName = "";
        fileHint = null;
        if (string.IsNullOrWhiteSpace(payload)) return false;

        var trimmed = payload.Trim();
        if (trimmed.StartsWith(ProgramPayloadPrefix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[ProgramPayloadPrefix.Length..].Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        var sep = trimmed.IndexOf('|');
        if (sep >= 0)
        {
            programName = trimmed[..sep].Trim();
            fileHint = trimmed[(sep + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(fileHint)) fileHint = null;
            return programName.Length > 0 || fileHint is not null;
        }

        if (trimmed.EndsWith(".fmprog", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(".fmint", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(".fmrec", StringComparison.OrdinalIgnoreCase))
        {
            fileHint = trimmed;
            programName = Path.GetFileNameWithoutExtension(trimmed);
            return true;
        }

        programName = trimmed;
        return true;
    }

    /// <summary>Encodes a UTF-8 string into a standard ISO/IEC 18004 QR Code matrix (Version 1–6, ECC M/L).</summary>
    public static bool[,] EncodeMatrix(string payload)
    {
        payload ??= "";
        var bytes = Encoding.UTF8.GetBytes(payload);
        if (bytes.Length > 134)
        {
            payload = TruncateUtf8(payload, 134);
            bytes = Encoding.UTF8.GetBytes(payload);
        }

        var spec = SelectSpec(bytes.Length);
        var dataCodewords = BuildByteModeCodewords(bytes, spec.DataCodewords);
        var allCodewords = BuildInterleavedCodewords(dataCodewords, spec);

        var size = spec.Size;
        var isFunction = new bool[size, size];
        var baseModules = new bool[size, size];
        DrawFunctionPatterns(baseModules, isFunction, spec.Version);
        PlaceDataBits(baseModules, isFunction, allCodewords);

        var bestPenalty = int.MaxValue;
        bool[,]? bestMatrix = null;

        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, mask);
            DrawFormatBits(candidate, spec.FormatEccBits, mask);
            var penalty = ComputePenalty(candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMatrix = candidate;
            }
        }

        return bestMatrix!;
    }

    /// <summary>Renders a crisp inline SVG with 4-module quiet zone and data-fm-qr metadata attribute.</summary>
    public static string RenderSvg(string payload, int pixelSize = 112)
    {
        var matrix = EncodeMatrix(payload);
        var n = matrix.GetLength(0);
        const int quiet = 4;
        var total = n + quiet * 2;
        var px = Math.Clamp(pixelSize, 48, 1024);

        var sb = new StringBuilder(n * n * 6);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(px)
          .Append("\" height=\"").Append(px)
          .Append("\" viewBox=\"0 0 ").Append(total).Append(' ').Append(total)
          .Append("\" shape-rendering=\"crispEdges\" data-fm-qr=\"").Append(WebUtility.HtmlEncode(payload))
          .Append("\" role=\"img\" aria-label=\"QR\">")
          .Append("<rect width=\"").Append(total).Append("\" height=\"").Append(total).Append("\" fill=\"#ffffff\"/>")
          .Append("<path fill=\"#111827\" d=\"");

        for (var r = 0; r < n; r++)
        {
            var c = 0;
            while (c < n)
            {
                if (!matrix[r, c]) { c++; continue; }
                var start = c;
                while (c < n && matrix[r, c]) c++;
                var run = c - start;
                sb.Append('M').Append(start + quiet).Append(' ').Append(r + quiet)
                  .Append('h').Append(run).Append("v1h-").Append(run).Append('z');
            }
        }

        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    /// <summary>Renders a crisp 24-bit uncompressed BMP with 4-module quiet zone.</summary>
    public static byte[] RenderBmp(string payload, int pixelSize = 140)
    {
        var matrix = EncodeMatrix(payload);
        var n = matrix.GetLength(0);
        const int quiet = 4;
        var totalModules = n + quiet * 2;
        var scale = Math.Max(2, Math.Clamp(pixelSize, 64, 1024) / totalModules);
        var dim = totalModules * scale;

        var rowStride = ((dim * 3 + 3) / 4) * 4;
        var imageSize = rowStride * dim;
        var fileSize = 54 + imageSize;
        var bmp = new byte[fileSize];

        // BITMAPFILEHEADER (14 bytes)
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        WriteInt32LE(bmp, 2, fileSize);
        WriteInt32LE(bmp, 10, 54);

        // BITMAPINFOHEADER (40 bytes)
        WriteInt32LE(bmp, 14, 40);
        WriteInt32LE(bmp, 18, dim);
        WriteInt32LE(bmp, 22, dim);
        WriteInt16LE(bmp, 26, 1);
        WriteInt16LE(bmp, 28, 24);
        WriteInt32LE(bmp, 34, imageSize);
        WriteInt32LE(bmp, 38, 3780);
        WriteInt32LE(bmp, 42, 3780);

        Array.Fill(bmp, (byte)255, 54, imageSize);

        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
            {
                if (!matrix[r, c]) continue;
                var y0 = (r + quiet) * scale;
                var x0 = (c + quiet) * scale;
                for (var dy = 0; dy < scale; dy++)
                {
                    var bmpRow = dim - 1 - (y0 + dy);
                    var rowOffset = 54 + bmpRow * rowStride;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var p = rowOffset + (x0 + dx) * 3;
                        bmp[p] = 17;
                        bmp[p + 1] = 24;
                        bmp[p + 2] = 39;
                    }
                }
            }
        }

        return bmp;
    }

    /// <summary>Renders a crisp grayscale PNG with embedded iTXt FMPROG metadata chunk (zero external dependencies).</summary>
    public static byte[] RenderPng(string payload, int pixelSize = 140)
    {
        var matrix = EncodeMatrix(payload);
        var n = matrix.GetLength(0);
        const int quiet = 4;
        var totalModules = n + quiet * 2;
        var scale = Math.Max(2, Math.Clamp(pixelSize, 64, 1024) / totalModules);
        var dim = totalModules * scale;

        var raw = new byte[(dim + 1) * dim];
        for (var y = 0; y < dim; y++)
        {
            var rowStart = y * (dim + 1);
            raw[rowStart] = 0; // Filter type None
            var modR = y / scale - quiet;
            for (var x = 0; x < dim; x++)
            {
                var modC = x / scale - quiet;
                var dark = modR >= 0 && modR < n && modC >= 0 && modC < n && matrix[modR, modC];
                raw[rowStart + 1 + x] = dark ? (byte)17 : (byte)255;
            }
        }

        byte[] compressed;
        using (var msZ = new MemoryStream())
        {
            using (var zs = new ZLibStream(msZ, CompressionLevel.Optimal, leaveOpen: true))
                zs.Write(raw, 0, raw.Length);
            compressed = msZ.ToArray();
        }

        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        var ihdr = new byte[13];
        WriteInt32BE(ihdr, 0, dim);
        WriteInt32BE(ihdr, 4, dim);
        ihdr[8] = 8; // 8-bit
        ihdr[9] = 0; // Grayscale
        WritePngChunk(ms, "IHDR", ihdr);

        // Embed UTF-8 iTXt metadata chunk for fast lossless extraction
        var kw = Encoding.ASCII.GetBytes("FMPROG");
        var textBytes = Encoding.UTF8.GetBytes(payload ?? "");
        var itxt = new byte[kw.Length + 5 + textBytes.Length];
        Buffer.BlockCopy(kw, 0, itxt, 0, kw.Length);
        // [0] null sep, [1] compFlag=0, [2] compMethod=0, [3] langTag empty null, [4] translatedKw empty null
        Buffer.BlockCopy(textBytes, 0, itxt, kw.Length + 5, textBytes.Length);
        WritePngChunk(ms, "iTXt", itxt);

        WritePngChunk(ms, "IDAT", compressed);
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    /// <summary>
    /// Extracts a FlashMeasure program QR payload from an HTML report (data-fm-qr),
    /// PNG (embedded iTXt/tEXt chunk or QR pixel decode), BMP (QR pixel decode),
    /// JPG (embedded marker), or direct .fmprog/.fmint/.fmrec file.
    /// </summary>
    public static bool TryExtractProgramPayloadFromFile(string filePath, out string payload)
    {
        payload = "";
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is ".fmprog" or ".fmint" or ".fmrec")
        {
            payload = ProgramPayloadPrefix + Path.GetFullPath(filePath);
            return true;
        }

        try
        {
            if (ext is ".html" or ".htm" or ".svg")
            {
                var html = File.ReadAllText(filePath, Encoding.UTF8);
                var m = DataFmQrRegex().Match(html);
                if (m.Success)
                {
                    var decoded = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                    if (!string.IsNullOrWhiteSpace(decoded))
                    {
                        payload = decoded;
                        return true;
                    }
                }
                return false;
            }

            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > 32 * 1024 * 1024) return false;
            var bytes = File.ReadAllBytes(filePath);

            // 1. PNG: try iTXt/tEXt metadata first, then pure-managed pixel decode
            if (IsPngSignature(bytes))
            {
                if (TryExtractFromPngMetadata(bytes, out payload)) return true;
                if (TryDecodePngGrayscale(bytes, out var gray, out var w, out var h) &&
                    TryScanQrFromGrayscale(gray, w, h, out payload))
                    return true;
            }

            // 2. BMP: pure-managed pixel decode
            if (bytes.Length >= 54 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            {
                if (TryDecodeBmpGrayscale(bytes, out var gray, out var w, out var h) &&
                    TryScanQrFromGrayscale(gray, w, h, out payload))
                    return true;
            }

            // 3. Fallback: scan embedded ASCII/UTF-8 FMPROG: marker (e.g. JPEG COM/EXIF or custom metadata)
            if (TryScanEmbeddedMarker(bytes, out payload)) return true;
        }
        catch
        {
            // Never throw on malformed external files
        }

        return false;
    }

    /// <summary>Decodes a clean Version 1–6 QR matrix back into its Byte-mode UTF-8 payload.</summary>
    public static bool TryDecodeMatrix(bool[,] matrix, out string payload)
    {
        payload = "";
        var size = matrix.GetLength(0);
        if (size != matrix.GetLength(1) || size < 21 || size > 41 || (size - 17) % 4 != 0)
            return false;
        var version = (size - 17) / 4;

        // Read both redundant 15-bit format copies
        var fmt1 = ReadFormatBitsCopy1(matrix);
        var fmt2 = ReadFormatBitsCopy2(matrix);

        if (!TryMatchFormatBits(fmt1, fmt2, out var eccLevel, out var mask))
            return false;

        var spec = eccLevel == EccLevel.M ? SpecsM[version - 1] : SpecsL[version - 1];
        var isFunction = new bool[size, size];
        var dummy = new bool[size, size];
        DrawFunctionPatterns(dummy, isFunction, version);

        var bits = ReadDataBits(matrix, isFunction, mask, spec.TotalCodewords * 8);
        if (bits.Length < spec.TotalCodewords * 8) return false;

        var codewords = new byte[spec.TotalCodewords];
        for (var i = 0; i < spec.TotalCodewords; i++)
        {
            byte val = 0;
            for (var b = 0; b < 8; b++)
                val = (byte)((val << 1) | (bits[i * 8 + b] ? 1 : 0));
            codewords[i] = val;
        }

        // De-interleave data blocks (all V1–V6 L/M blocks have uniform size)
        var data = new byte[spec.DataCodewords];
        var dp = 0;
        for (var blk = 0; blk < spec.NumBlocks; blk++)
        {
            for (var j = 0; j < spec.DataPerBlock; j++)
            {
                var srcIdx = j * spec.NumBlocks + blk;
                data[dp++] = codewords[srcIdx];
            }
        }

        // Parse Byte mode (0100) stream
        var bitPos = 0;
        int ReadBits(int count)
        {
            var v = 0;
            for (var i = 0; i < count; i++)
            {
                var byteIdx = bitPos >> 3;
                var bitIdx = 7 - (bitPos & 7);
                bitPos++;
                if (byteIdx >= data.Length) return -1;
                v = (v << 1) | ((data[byteIdx] >> bitIdx) & 1);
            }
            return v;
        }

        var mode = ReadBits(4);
        if (mode != 0b0100) return false;
        var len = ReadBits(8);
        if (len <= 0 || len > spec.MaxByteCapacity) return false;

        var outBytes = new byte[len];
        for (var i = 0; i < len; i++)
        {
            var v = ReadBits(8);
            if (v < 0) return false;
            outBytes[i] = (byte)v;
        }

        var text = Encoding.UTF8.GetString(outBytes);
        if (string.IsNullOrWhiteSpace(text)) return false;
        payload = text;
        return true;
    }

    // =========================================================================
    // QR Encoding Internals (ISO/IEC 18004)
    // =========================================================================

    private static QrSpec SelectSpec(int byteLength)
    {
        foreach (var s in SpecsM)
            if (byteLength <= s.MaxByteCapacity) return s;
        foreach (var s in SpecsL)
            if (byteLength <= s.MaxByteCapacity) return s;
        return SpecsL[^1];
    }

    private static byte[] BuildByteModeCodewords(byte[] data, int targetCodewords)
    {
        var capacityBits = targetCodewords * 8;
        var bits = new List<bool>(capacityBits);

        void AppendBits(int value, int bitCount)
        {
            for (var i = bitCount - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }

        // Byte mode indicator (0100) + 8-bit byte count (Versions 1–9)
        AppendBits(0b0100, 4);
        AppendBits(data.Length, 8);
        foreach (var b in data)
            AppendBits(b, 8);

        // Terminator (up to 4 zero bits)
        var term = Math.Min(4, capacityBits - bits.Count);
        for (var i = 0; i < term; i++) bits.Add(false);

        // Pad to byte boundary
        while (bits.Count % 8 != 0) bits.Add(false);

        var codewords = new byte[targetCodewords];
        var nBytes = bits.Count / 8;
        for (var i = 0; i < nBytes; i++)
        {
            byte v = 0;
            for (var b = 0; b < 8; b++)
                v = (byte)((v << 1) | (bits[i * 8 + b] ? 1 : 0));
            codewords[i] = v;
        }

        // Pad alternating 0xEC, 0x11
        var padToggle = false;
        for (var i = nBytes; i < targetCodewords; i++)
        {
            codewords[i] = padToggle ? (byte)0x11 : (byte)0xEC;
            padToggle = !padToggle;
        }
        return codewords;
    }

    private static byte[] BuildInterleavedCodewords(byte[] dataCodewords, QrSpec spec)
    {
        var gen = BuildRsGenerator(spec.EcPerBlock);
        var dataBlocks = new byte[spec.NumBlocks][];
        var ecBlocks = new byte[spec.NumBlocks][];

        var offset = 0;
        for (var b = 0; b < spec.NumBlocks; b++)
        {
            var blk = new byte[spec.DataPerBlock];
            Buffer.BlockCopy(dataCodewords, offset, blk, 0, spec.DataPerBlock);
            offset += spec.DataPerBlock;
            dataBlocks[b] = blk;
            ecBlocks[b] = ComputeRsEcc(blk, gen);
        }

        var result = new byte[spec.TotalCodewords];
        var p = 0;
        for (var i = 0; i < spec.DataPerBlock; i++)
            for (var b = 0; b < spec.NumBlocks; b++)
                result[p++] = dataBlocks[b][i];

        for (var i = 0; i < spec.EcPerBlock; i++)
            for (var b = 0; b < spec.NumBlocks; b++)
                result[p++] = ecBlocks[b][i];

        return result;
    }

    private static byte GfMul(byte a, byte b) =>
        a == 0 || b == 0 ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static byte[] BuildRsGenerator(int degree)
    {
        var poly = new byte[] { 1 };
        for (var i = 0; i < degree; i++)
        {
            var root = GfExp[i];
            var next = new byte[poly.Length + 1];
            for (var j = 0; j < poly.Length; j++)
            {
                next[j] ^= poly[j];
                next[j + 1] ^= GfMul(poly[j], root);
            }
            poly = next;
        }
        return poly;
    }

    private static byte[] ComputeRsEcc(byte[] data, byte[] generator)
    {
        var ecLen = generator.Length - 1;
        var rem = new byte[ecLen];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Buffer.BlockCopy(rem, 1, rem, 0, ecLen - 1);
            rem[ecLen - 1] = 0;
            if (factor == 0) continue;
            for (var j = 0; j < ecLen; j++)
                rem[j] ^= GfMul(generator[j + 1], factor);
        }
        return rem;
    }

    private static void DrawFunctionPatterns(bool[,] mat, bool[,] isFunc, int version)
    {
        var n = mat.GetLength(0);

        void SetFunc(int r, int c, bool dark)
        {
            if (r < 0 || r >= n || c < 0 || c >= n) return;
            mat[r, c] = dark;
            isFunc[r, c] = true;
        }

        // 3 Finder patterns + 1-module separators
        void DrawFinder(int top, int left)
        {
            for (var dr = -1; dr <= 7; dr++)
            {
                for (var dc = -1; dc <= 7; dc++)
                {
                    var r = top + dr;
                    var c = left + dc;
                    if (r < 0 || r >= n || c < 0 || c >= n) continue;
                    var inFinder = dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6;
                    var dist = Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3));
                    SetFunc(r, c, inFinder && dist != 2);
                }
            }
        }

        DrawFinder(0, 0);
        DrawFinder(0, n - 7);
        DrawFinder(n - 7, 0);

        // Alignment pattern for Versions 2–6 at (n - 7, n - 7)
        if (version >= 2)
        {
            var center = n - 7;
            for (var dr = -2; dr <= 2; dr++)
                for (var dc = -2; dc <= 2; dc++)
                    SetFunc(center + dr, center + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
        }

        // Timing patterns
        for (var i = 8; i < n - 8; i++)
        {
            SetFunc(6, i, i % 2 == 0);
            SetFunc(i, 6, i % 2 == 0);
        }

        // Always-dark module
        SetFunc(n - 8, 8, true);

        // Reserve format info cells (drawn after masking)
        for (var i = 0; i <= 8; i++)
        {
            if (i != 6) { isFunc[8, i] = true; isFunc[i, 8] = true; }
        }
        for (var i = n - 8; i < n; i++)
            isFunc[8, i] = true;
        for (var i = n - 7; i < n; i++)
            isFunc[i, 8] = true;
    }

    private static void PlaceDataBits(bool[,] mat, bool[,] isFunc, byte[] codewords)
    {
        var n = mat.GetLength(0);
        var totalBits = codewords.Length * 8;
        var bitIdx = 0;
        var upward = true;

        for (var col = n - 1; col >= 1; col -= 2)
        {
            if (col == 6) col--; // Skip vertical timing strip
            for (var i = 0; i < n; i++)
            {
                var row = upward ? n - 1 - i : i;
                for (var dx = 0; dx < 2; dx++)
                {
                    var x = col - dx;
                    if (isFunc[row, x]) continue;
                    var dark = false;
                    if (bitIdx < totalBits)
                    {
                        dark = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    mat[row, x] = dark;
                }
            }
            upward = !upward;
        }
    }

    private static bool[] ReadDataBits(bool[,] mat, bool[,] isFunc, int mask, int bitCount)
    {
        var n = mat.GetLength(0);
        var bits = new bool[bitCount];
        var bitIdx = 0;
        var upward = true;

        for (var col = n - 1; col >= 1 && bitIdx < bitCount; col -= 2)
        {
            if (col == 6) col--;
            for (var i = 0; i < n && bitIdx < bitCount; i++)
            {
                var row = upward ? n - 1 - i : i;
                for (var dx = 0; dx < 2 && bitIdx < bitCount; dx++)
                {
                    var x = col - dx;
                    if (isFunc[row, x]) continue;
                    bits[bitIdx++] = mat[row, x] ^ MaskApplies(mask, row, x);
                }
            }
            upward = !upward;
        }
        return bits;
    }

    private static bool MaskApplies(int mask, int r, int c) => mask switch
    {
        0 => (r + c) % 2 == 0,
        1 => r % 2 == 0,
        2 => c % 3 == 0,
        3 => (r + c) % 3 == 0,
        4 => (r / 2 + c / 3) % 2 == 0,
        5 => (r * c) % 2 + (r * c) % 3 == 0,
        6 => ((r * c) % 2 + (r * c) % 3) % 2 == 0,
        7 => ((r + c) % 2 + (r * c) % 3) % 2 == 0,
        _ => false
    };

    private static void ApplyMask(bool[,] mat, bool[,] isFunc, int mask)
    {
        var n = mat.GetLength(0);
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
                if (!isFunc[r, c] && MaskApplies(mask, r, c))
                    mat[r, c] = !mat[r, c];
    }

    private static int ComputeFormatBits(int eccBits, int mask)
    {
        var data = (eccBits << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        return ((data << 10) | rem) ^ 0x5412;
    }

    private static void DrawFormatBits(bool[,] mat, int eccBits, int mask)
    {
        var n = mat.GetLength(0);
        var bits = ComputeFormatBits(eccBits, mask);
        bool Bit(int k) => ((bits >> k) & 1) != 0;

        // Copy 1 (around top-left finder): LSB=bit 0 at (0,8) .. MSB=bit 14 at (8,0)
        for (var i = 0; i <= 5; i++) mat[i, 8] = Bit(i);
        mat[7, 8] = Bit(6);
        mat[8, 8] = Bit(7);
        mat[8, 7] = Bit(8);
        for (var i = 9; i < 15; i++) mat[8, 14 - i] = Bit(i);

        // Copy 2 (top-right & bottom-left): LSB=bit 0 at (8,n-1) .. MSB=bit 14 at (n-1,8)
        for (var i = 0; i < 8; i++) mat[8, n - 1 - i] = Bit(i);
        for (var i = 8; i < 15; i++) mat[n - 15 + i, 8] = Bit(i);
        mat[n - 8, 8] = true;
    }

    private static int ReadFormatBitsCopy1(bool[,] mat)
    {
        var v = 0;
        for (var i = 14; i >= 9; i--) v = (v << 1) | (mat[8, 14 - i] ? 1 : 0);
        v = (v << 1) | (mat[8, 7] ? 1 : 0);
        v = (v << 1) | (mat[8, 8] ? 1 : 0);
        v = (v << 1) | (mat[7, 8] ? 1 : 0);
        for (var i = 5; i >= 0; i--) v = (v << 1) | (mat[i, 8] ? 1 : 0);
        return v;
    }

    private static int ReadFormatBitsCopy2(bool[,] mat)
    {
        var n = mat.GetLength(0);
        var v = 0;
        for (var i = 14; i >= 8; i--) v = (v << 1) | (mat[n - 15 + i, 8] ? 1 : 0);
        for (var i = 7; i >= 0; i--) v = (v << 1) | (mat[8, n - 1 - i] ? 1 : 0);
        return v;
    }

    private static bool TryMatchFormatBits(int fmt1, int fmt2, out EccLevel eccLevel, out int mask)
    {
        eccLevel = EccLevel.M;
        mask = 0;
        var bestDist = 4; // Max 3 bit errors allowed by BCH(15,5)

        foreach (var (lvl, bits) in new[] { (EccLevel.M, 0b00), (EccLevel.L, 0b01) })
        {
            for (var m = 0; m < 8; m++)
            {
                var expected = ComputeFormatBits(bits, m);
                var d1 = PopCount(fmt1 ^ expected);
                var d2 = PopCount(fmt2 ^ expected);
                var d = Math.Min(d1, d2);
                if (d < bestDist)
                {
                    bestDist = d;
                    eccLevel = lvl;
                    mask = m;
                }
            }
        }
        return bestDist <= 3;
    }

    private static int PopCount(int v)
    {
        var c = 0;
        while (v != 0) { v &= v - 1; c++; }
        return c;
    }

    private static int ComputePenalty(bool[,] mat)
    {
        var n = mat.GetLength(0);
        var penalty = 0;

        // Rule 1: 5+ consecutive same-color modules in row or column
        for (var r = 0; r < n; r++)
        {
            var runLen = 1;
            for (var c = 1; c < n; c++)
            {
                if (mat[r, c] == mat[r, c - 1])
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else runLen = 1;
            }
        }
        for (var c = 0; c < n; c++)
        {
            var runLen = 1;
            for (var r = 1; r < n; r++)
            {
                if (mat[r, c] == mat[r - 1, c])
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else runLen = 1;
            }
        }

        // Rule 2: 2x2 same-color blocks
        for (var r = 0; r < n - 1; r++)
            for (var c = 0; c < n - 1; c++)
                if (mat[r, c] == mat[r, c + 1] && mat[r, c] == mat[r + 1, c] && mat[r, c] == mat[r + 1, c + 1])
                    penalty += 3;

        // Rule 3: finder-like 1:1:3:1:1 patterns with 4 light modules on either side
        static bool MatchFinderPattern(bool[] line, int start)
        {
            var p1 = line[start] && !line[start + 1] && line[start + 2] && line[start + 3] && line[start + 4] && !line[start + 5] && line[start + 6]
                     && !line[start + 7] && !line[start + 8] && !line[start + 9] && !line[start + 10];
            var p2 = !line[start] && !line[start + 1] && !line[start + 2] && !line[start + 3]
                     && line[start + 4] && !line[start + 5] && line[start + 6] && line[start + 7] && line[start + 8] && !line[start + 9] && line[start + 10];
            return p1 || p2;
        }
        var buf = new bool[n];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++) buf[c] = mat[r, c];
            for (var c = 0; c <= n - 11; c++) if (MatchFinderPattern(buf, c)) penalty += 40;
        }
        for (var c = 0; c < n; c++)
        {
            for (var r = 0; r < n; r++) buf[r] = mat[r, c];
            for (var r = 0; r <= n - 11; r++) if (MatchFinderPattern(buf, r)) penalty += 40;
        }

        // Rule 4: dark module balance around 50%
        var dark = 0;
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
                if (mat[r, c]) dark++;
        var total = n * n;
        var k = Math.Abs(dark * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    // =========================================================================
    // Pure Managed PNG / BMP Decoding & QR Grid Scanner
    // =========================================================================

    private static bool TryScanQrFromGrayscale(byte[] gray, int width, int height, out string payload)
    {
        payload = "";
        if (width < 21 || height < 21 || gray.Length < width * height) return false;

        byte minG = 255, maxG = 0;
        for (var i = 0; i < width * height; i++)
        {
            var g = gray[i];
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
        }
        if (maxG - minG < 40) return false;
        var thresh = (minG + maxG) / 2;

        // Locate bounding box of dark pixels (for cropped or clean QR images)
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var rowOff = y * width;
            for (var x = 0; x < width; x++)
            {
                if (gray[rowOff + x] < thresh)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        var boxW = maxX - minX + 1;
        var boxH = maxY - minY + 1;
        if (boxW < 21 || boxH < 21) return false;
        var aspect = (double)boxW / boxH;
        if (aspect < 0.85 || aspect > 1.15) return false;

        // Try candidate Version 1–6 matrix sizes ordered by match against top-left 7-module finder bar width
        var probeY = Math.Min(maxY, minY + Math.Max(0, boxH / 80));
        var runStart = minX;
        while (runStart <= maxX && gray[probeY * width + runStart] >= thresh) runStart++;
        var runEnd = runStart;
        while (runEnd <= maxX && gray[probeY * width + runEnd] < thresh) runEnd++;
        var estMod = Math.Max(1.0, (runEnd - runStart) / 7.0);

        var candidateSizes = new[] { 21, 25, 29, 33, 37, 41 }
            .OrderBy(sz => Math.Abs(boxW / (double)sz - estMod))
            .ToArray();

        foreach (var n in candidateSizes)
        {
            var cellW = (double)boxW / n;
            var cellH = (double)boxH / n;
            if (cellW < 1.0 || cellH < 1.0) continue;

            var mat = new bool[n, n];
            for (var r = 0; r < n; r++)
            {
                var cy = Math.Clamp((int)Math.Round(minY + (r + 0.5) * cellH), 0, height - 1);
                for (var c = 0; c < n; c++)
                {
                    var cx = Math.Clamp((int)Math.Round(minX + (c + 0.5) * cellW), 0, width - 1);
                    mat[r, c] = gray[cy * width + cx] < thresh;
                }
            }

            if (VerifyThreeFinders(mat) && TryDecodeMatrix(mat, out payload))
                return true;
        }
        return false;
    }

    private static bool VerifyThreeFinders(bool[,] mat)
    {
        var n = mat.GetLength(0);
        bool CheckFinder(int top, int left)
        {
            var mismatches = 0;
            for (var dr = 0; dr < 7; dr++)
            {
                for (var dc = 0; dc < 7; dc++)
                {
                    var expected = Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3)) != 2;
                    if (mat[top + dr, left + dc] != expected) mismatches++;
                }
            }
            return mismatches <= 3;
        }
        return CheckFinder(0, 0) && CheckFinder(0, n - 7) && CheckFinder(n - 7, 0);
    }

    private static bool IsPngSignature(byte[] b) =>
        b.Length >= 33 && b[0] == 137 && b[1] == 80 && b[2] == 78 && b[3] == 71 &&
        b[4] == 13 && b[5] == 10 && b[6] == 26 && b[7] == 10;

    private static bool TryExtractFromPngMetadata(byte[] png, out string payload)
    {
        payload = "";
        var pos = 8;
        while (pos + 12 <= png.Length)
        {
            var len = ReadInt32BE(png, pos);
            if (len < 0 || pos + 12 + len > png.Length) break;
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            var dataStart = pos + 8;

            if (type == "tEXt" && len > 0)
            {
                var nul = Array.IndexOf(png, (byte)0, dataStart, len);
                if (nul > dataStart)
                {
                    var kw = Encoding.ASCII.GetString(png, dataStart, nul - dataStart);
                    var val = Encoding.UTF8.GetString(png, nul + 1, dataStart + len - (nul + 1)).Trim();
                    if (string.Equals(kw, "FMPROG", StringComparison.OrdinalIgnoreCase) && val.Length > 0)
                    {
                        payload = val;
                        return true;
                    }
                    if (val.Contains(ProgramPayloadPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var idx = val.IndexOf(ProgramPayloadPrefix, StringComparison.OrdinalIgnoreCase);
                        payload = val[idx..].Trim();
                        return true;
                    }
                }
            }
            else if (type == "iTXt" && len > 5)
            {
                var nul1 = Array.IndexOf(png, (byte)0, dataStart, len);
                if (nul1 > dataStart && nul1 + 3 < dataStart + len)
                {
                    var kw = Encoding.ASCII.GetString(png, dataStart, nul1 - dataStart);
                    var compFlag = png[nul1 + 1];
                    var langStart = nul1 + 3;
                    var nul2 = Array.IndexOf(png, (byte)0, langStart, dataStart + len - langStart);
                    if (nul2 >= langStart)
                    {
                        var transStart = nul2 + 1;
                        var nul3 = Array.IndexOf(png, (byte)0, transStart, dataStart + len - transStart);
                        if (nul3 >= transStart && compFlag == 0)
                        {
                            var textStart = nul3 + 1;
                            var val = Encoding.UTF8.GetString(png, textStart, dataStart + len - textStart).Trim();
                            if (string.Equals(kw, "FMPROG", StringComparison.OrdinalIgnoreCase) && val.Length > 0)
                            {
                                payload = val;
                                return true;
                            }
                        }
                    }
                }
            }
            else if (type == "IEND") break;

            pos += 12 + len;
        }
        return false;
    }

    private static bool TryDecodePngGrayscale(byte[] png, out byte[] gray, out int width, out int height)
    {
        gray = [];
        width = height = 0;
        var pos = 8;
        int bitDepth = 0, colorType = 0, interlace = 0;
        using var idat = new MemoryStream();

        while (pos + 12 <= png.Length)
        {
            var len = ReadInt32BE(png, pos);
            if (len < 0 || pos + 12 + len > png.Length) break;
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            var dataStart = pos + 8;

            if (type == "IHDR" && len >= 13)
            {
                width = ReadInt32BE(png, dataStart);
                height = ReadInt32BE(png, dataStart + 4);
                bitDepth = png[dataStart + 8];
                colorType = png[dataStart + 9];
                interlace = png[dataStart + 12];
            }
            else if (type == "IDAT" && len > 0)
            {
                idat.Write(png, dataStart, len);
            }
            else if (type == "IEND") break;
            pos += 12 + len;
        }

        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || bitDepth != 8 || interlace != 0)
            return false;

        var bpp = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (bpp == 0) return false;

        var stride = width * bpp;
        var expected = (stride + 1) * height;
        byte[] raw;
        try
        {
            idat.Position = 0;
            using var zs = new ZLibStream(idat, CompressionMode.Decompress);
            using var outMs = new MemoryStream(expected);
            zs.CopyTo(outMs);
            raw = outMs.ToArray();
        }
        catch { return false; }

        if (raw.Length < expected) return false;

        var prev = new byte[stride];
        var curr = new byte[stride];
        gray = new byte[width * height];

        static byte Paeth(byte a, byte b, byte c)
        {
            var p = a + b - c;
            var pa = Math.Abs(p - a);
            var pb = Math.Abs(p - b);
            var pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        for (var y = 0; y < height; y++)
        {
            var rowOff = y * (stride + 1);
            var filter = raw[rowOff];
            for (var i = 0; i < stride; i++)
            {
                var xByte = raw[rowOff + 1 + i];
                var a = i >= bpp ? curr[i - bpp] : (byte)0;
                var b = prev[i];
                var c = i >= bpp ? prev[i - bpp] : (byte)0;
                curr[i] = filter switch
                {
                    0 => xByte,
                    1 => (byte)(xByte + a),
                    2 => (byte)(xByte + b),
                    3 => (byte)(xByte + ((a + b) >> 1)),
                    4 => (byte)(xByte + Paeth(a, b, c)),
                    _ => xByte
                };
            }

            var dstRow = y * width;
            for (var x = 0; x < width; x++)
            {
                var off = x * bpp;
                gray[dstRow + x] = bpp switch
                {
                    1 or 2 => curr[off],
                    _ => (byte)((curr[off] * 77 + curr[off + 1] * 150 + curr[off + 2] * 29) >> 8)
                };
            }
            (prev, curr) = (curr, prev);
        }
        return true;
    }

    private static bool TryDecodeBmpGrayscale(byte[] bmp, out byte[] gray, out int width, out int height)
    {
        gray = [];
        width = height = 0;
        if (bmp.Length < 54) return false;
        var pixelOffset = ReadInt32LE(bmp, 10);
        width = ReadInt32LE(bmp, 18);
        var rawHeight = ReadInt32LE(bmp, 22);
        var topDown = rawHeight < 0;
        height = Math.Abs(rawHeight);
        var bpp = ReadInt16LE(bmp, 28);
        var compression = ReadInt32LE(bmp, 30);
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || compression != 0) return false;
        if (bpp is not (8 or 24 or 32)) return false;

        var bytesPerPx = bpp / 8;
        var stride = ((width * bytesPerPx + 3) / 4) * 4;
        if (pixelOffset < 54 || pixelOffset + stride * height > bmp.Length) return false;

        gray = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var srcY = topDown ? y : (height - 1 - y);
            var srcRow = pixelOffset + srcY * stride;
            var dstRow = y * width;
            for (var x = 0; x < width; x++)
            {
                var p = srcRow + x * bytesPerPx;
                gray[dstRow + x] = bytesPerPx == 1
                    ? bmp[p]
                    : (byte)((bmp[p + 2] * 77 + bmp[p + 1] * 150 + bmp[p] * 29) >> 8);
            }
        }
        return true;
    }

    private static bool TryScanEmbeddedMarker(byte[] bytes, out string payload)
    {
        payload = "";
        var marker = Encoding.ASCII.GetBytes(ProgramPayloadPrefix);
        var idx = bytes.AsSpan().IndexOf(marker.AsSpan());
        if (idx < 0) return false;
        var end = idx + marker.Length;
        var limit = Math.Min(bytes.Length, idx + 256);
        while (end < limit)
        {
            var b = bytes[end];
            if (b == 0 || b == (byte)'"' || b == (byte)'<' || b == (byte)'\r' || b == (byte)'\n') break;
            end++;
        }
        if (end <= idx + marker.Length) return false;
        var text = Encoding.UTF8.GetString(bytes, idx, end - idx).Trim();
        if (text.Length <= ProgramPayloadPrefix.Length) return false;
        payload = text;
        return true;
    }

    // =========================================================================
    // Low-Level Helpers (PNG CRC32, Endian, UTF-8 Truncate)
    // =========================================================================

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in type) c = Crc32Table[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = Crc32Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        var lenBuf = new byte[4];
        WriteInt32BE(lenBuf, 0, data.Length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        var crc = ComputeCrc32(typeBytes, data);
        var crcBuf = new byte[4];
        WriteInt32BE(crcBuf, 0, unchecked((int)crc));
        s.Write(lenBuf);
        s.Write(typeBytes);
        if (data.Length > 0) s.Write(data);
        s.Write(crcBuf);
    }

    private static void WriteInt32BE(byte[] b, int off, int v)
    {
        b[off] = (byte)(v >> 24);
        b[off + 1] = (byte)(v >> 16);
        b[off + 2] = (byte)(v >> 8);
        b[off + 3] = (byte)v;
    }

    private static int ReadInt32BE(byte[] b, int off) =>
        (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];

    private static void WriteInt32LE(byte[] b, int off, int v)
    {
        b[off] = (byte)v;
        b[off + 1] = (byte)(v >> 8);
        b[off + 2] = (byte)(v >> 16);
        b[off + 3] = (byte)(v >> 24);
    }

    private static void WriteInt16LE(byte[] b, int off, short v)
    {
        b[off] = (byte)v;
        b[off + 1] = (byte)(v >> 8);
    }

    private static int ReadInt32LE(byte[] b, int off) =>
        b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24);

    private static short ReadInt16LE(byte[] b, int off) =>
        (short)(b[off] | (b[off + 1] << 8));

    private static string TruncateUtf8(string s, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
        var sb = new StringBuilder(s.Length);
        var count = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(s);
        while (enumerator.MoveNext())
        {
            var elem = enumerator.GetTextElement();
            var bytes = Encoding.UTF8.GetByteCount(elem);
            if (count + bytes > maxBytes) break;
            sb.Append(elem);
            count += bytes;
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"data-fm-qr\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex DataFmQrRegex();
}
