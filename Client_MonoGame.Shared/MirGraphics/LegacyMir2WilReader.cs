using System;
using System.Buffers.Binary;
using System.IO;

namespace MonoShare.MirGraphics
{
    /// <summary>
    /// Reader for the classic Delphi Mir2 WIL/WIX pair described by WIL.pas
    /// and wmUtil.pas in lzxsz/MIR2. This is deliberately separate from
    /// Crystal's versioned .Lib reader (MLibrary).
    /// </summary>
    public sealed class LegacyMir2WilReader : IDisposable
    {
        private const int LegacyHeaderSize = 56;
        private const int CurrentHeaderSize = 60;
        private const int PaletteBytes = 256 * 4; // Delphi TRGBQuad[256]
        private const int MaximumFrameDimension = 8192;

        private readonly Stream _wil;
        private readonly Stream? _wix;
        private readonly bool _leaveOpen;
        private readonly object _readGate = new object();
        private readonly int[] _frameOffsets;
        private readonly byte[] _palette;
        private readonly int _frameInfoSize;
        private bool _disposed;

        public int ImageCount { get; }
        public int IndexCount { get; }
        public int FrameCount => Math.Min(ImageCount, IndexCount);
        public int ColorCount { get; }
        public int DeclaredPaletteSize { get; }
        public bool UsesLegacyHeader { get; }
        public int HeaderSize => UsesLegacyHeader ? LegacyHeaderSize : CurrentHeaderSize;
        public ReadOnlyMemory<byte> PaletteBgra => _palette;

        public LegacyMir2WilReader(string wilPath)
            : this(OpenPair(wilPath), leaveOpen: false)
        {
        }

        private LegacyMir2WilReader((Stream Wil, int[] Offsets, byte[] Palette, int ImageCount,
            int IndexCount, int ColorCount, int PaletteSize, bool Legacy) data, bool leaveOpen)
        {
            _wil = data.Wil;
            _wix = null; // The path-based constructor closes its WIX stream after indexing.
            _leaveOpen = leaveOpen;
            _frameOffsets = data.Offsets;
            _palette = data.Palette;
            ImageCount = data.ImageCount;
            IndexCount = data.IndexCount;
            ColorCount = data.ColorCount;
            DeclaredPaletteSize = data.PaletteSize;
            UsesLegacyHeader = data.Legacy;
            _frameInfoSize = UsesLegacyHeader ? 8 : 12;
        }

        private static (Stream Wil, int[] Offsets, byte[] Palette, int ImageCount,
            int IndexCount, int ColorCount, int PaletteSize, bool Legacy) OpenPair(string wilPath)
        {
            if (string.IsNullOrWhiteSpace(wilPath))
                throw new ArgumentException("A WIL path is required.", nameof(wilPath));

            Stream wil = File.Open(wilPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            try
            {
                string wixPath = ResolveIndexPath(wilPath);
                using Stream wix = File.Open(wixPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var data = ReadIndexAndPalette(wil, wix);
                return (wil, data.Offsets, data.Palette, data.ImageCount, data.IndexCount,
                    data.ColorCount, data.PaletteSize, data.Legacy);
            }
            catch
            {
                wil.Dispose();
                throw;
            }
        }

        private static string ResolveIndexPath(string wilPath)
        {
            foreach (string extension in new[] { ".WIX", ".wix", ".Wix" })
            {
                string candidate = Path.ChangeExtension(wilPath, extension);
                if (File.Exists(candidate))
                    return candidate;
            }

            throw new FileNotFoundException("Matching WIX index was not found.", Path.ChangeExtension(wilPath, ".WIX"));
        }

        public LegacyMir2WilReader(Stream wilStream, Stream wixStream, bool leaveOpen = true)
        {
            if (wilStream == null) throw new ArgumentNullException(nameof(wilStream));
            if (wixStream == null) throw new ArgumentNullException(nameof(wixStream));
            if (!wilStream.CanRead || !wilStream.CanSeek)
                throw new ArgumentException("WIL stream must be readable and seekable.", nameof(wilStream));
            if (!wixStream.CanRead || !wixStream.CanSeek)
                throw new ArgumentException("WIX stream must be readable and seekable.", nameof(wixStream));

            var data = ReadIndexAndPalette(wilStream, wixStream);
            _wil = wilStream;
            _wix = wixStream;
            _leaveOpen = leaveOpen;
            _frameOffsets = data.Offsets;
            _palette = data.Palette;
            ImageCount = data.ImageCount;
            IndexCount = data.IndexCount;
            ColorCount = data.ColorCount;
            DeclaredPaletteSize = data.PaletteSize;
            UsesLegacyHeader = data.Legacy;
            _frameInfoSize = UsesLegacyHeader ? 8 : 12;
        }

        private sealed class HeaderCandidate
        {
            public bool Legacy { get; init; }
            public int ImageCount { get; init; }
            public int IndexCount { get; init; }
            public int ColorCount { get; init; }
            public int PaletteSize { get; init; }
            public int[] Offsets { get; init; } = Array.Empty<int>();
            public byte[] Palette { get; init; } = Array.Empty<byte>();
        }

        private static (int[] Offsets, byte[] Palette, int ImageCount, int IndexCount,
            int ColorCount, int PaletteSize, bool Legacy) ReadIndexAndPalette(Stream wil, Stream wix)
        {
            // The Delphi implementation reads the 60-byte record, then treats
            // VerFlag == 0 as the old 56-byte header and rewinds four bytes.
            // In an old file, however, offset 56 is already palette data. Do
            // not classify a file from that DWORD alone: validate both paired
            // WIL/WIX layouts and accept only one structurally valid candidate.
            if (wil.Length < LegacyHeaderSize + PaletteBytes)
                throw new InvalidDataException("WIL file is too short for a header and palette.");
            if (wix.Length < 48)
                throw new InvalidDataException("WIX file is too short for an index header.");

            var candidates = new System.Collections.Generic.List<HeaderCandidate>(2);
            TryAddCandidate(wil, wix, legacy: true, candidates);
            if (wil.Length >= CurrentHeaderSize + PaletteBytes && wix.Length >= 52)
                TryAddCandidate(wil, wix, legacy: false, candidates);

            if (candidates.Count == 0)
                throw new InvalidDataException("WIL/WIX pair does not match either supported classic Mir2 header layout.");
            if (candidates.Count > 1)
                throw new InvalidDataException("WIL/WIX header layout is ambiguous; refusing to guess between legacy and current formats.");

            HeaderCandidate selected = candidates[0];
            return (selected.Offsets, selected.Palette, selected.ImageCount, selected.IndexCount,
                selected.ColorCount, selected.PaletteSize, selected.Legacy);
        }

        private static void TryAddCandidate(Stream wil, Stream wix, bool legacy,
            System.Collections.Generic.List<HeaderCandidate> candidates)
        {
            int wilHeaderSize = legacy ? LegacyHeaderSize : CurrentHeaderSize;
            int wixHeaderSize = legacy ? 48 : 52;
            int frameInfoSize = legacy ? 8 : 12;
            try
            {
                byte[] header = ReadAt(wil, 0, wilHeaderSize);
                int imageCount = ReadInt32(header, 44);
                int colorCount = ReadInt32(header, 48);
                int paletteSize = ReadInt32(header, 52);
                ValidateCount(imageCount, "WIL image count");
                if (colorCount < 0 || colorCount > 256)
                    return;
                if (paletteSize < 0 || paletteSize > 1024 * 1024)
                    return;

                byte[] palette = ReadAt(wil, wilHeaderSize, PaletteBytes);
                byte[] wixHeader = ReadAt(wix, 0, wixHeaderSize);
                int indexCount = ReadInt32(wixHeader, 44);
                ValidateCount(indexCount, "WIX index count");
                if (indexCount < imageCount)
                    return;

                long tableBytes = checked((long)indexCount * sizeof(int));
                if (wix.Length - wixHeaderSize < tableBytes)
                    return;

                int[] offsets = new int[indexCount];
                wix.Position = wixHeaderSize;
                byte[] value = new byte[4];
                int validatedFrames = 0;
                for (int i = 0; i < indexCount; i++)
                {
                    ReadExactly(wix, value, 0, 4);
                    int position = ReadInt32(value, 0);
                    offsets[i] = position;
                    if (position == 0)
                        continue;
                    if (position < wilHeaderSize + PaletteBytes ||
                        position > wil.Length - frameInfoSize)
                        return;

                    byte[] info = ReadAt(wil, position, frameInfoSize);
                    int width = ReadInt16(info, 0);
                    int height = ReadInt16(info, 2);
                    if (width <= 0 || height <= 0 ||
                        width > MaximumFrameDimension || height > MaximumFrameDimension ||
                        (long)width * height > 16_777_216)
                        return;

                    long packedEnd = (long)position + frameInfoSize + (long)width * height;
                    int alignedStride = checked((width + 3) & ~3);
                    long alignedEnd = (long)position + frameInfoSize + (long)alignedStride * height;
                    if (packedEnd > wil.Length && alignedEnd > wil.Length)
                        return;
                    validatedFrames++;
                }

                // A non-empty image library should have at least one real frame
                // position. Empty/sentinel entries are allowed alongside frames.
                if (imageCount > 0 && validatedFrames == 0)
                    return;

                candidates.Add(new HeaderCandidate
                {
                    Legacy = legacy,
                    ImageCount = imageCount,
                    IndexCount = indexCount,
                    ColorCount = colorCount,
                    PaletteSize = paletteSize,
                    Offsets = offsets,
                    Palette = palette
                });
            }
            catch (Exception ex) when (ex is InvalidDataException ||
                                       ex is EndOfStreamException ||
                                       ex is OverflowException ||
                                       ex is ArgumentOutOfRangeException)
            {
                // An invalid candidate is expected while probing the alternate
                // header layout; the caller reports a pair-level diagnostic.
            }
        }

        /// <summary>
        /// Decodes the indexed 8-bit palette frame. WIL.pas reads raw indexed
        /// pixels (not RLE); its DirectDraw path uses DWORD-aligned rows and
        /// reverses row order while copying to the surface.
        /// </summary>
        public LegacyMir2WilFrame ReadFrame(int frameIndex, bool dwordAlignedRows = true, bool reverseRows = true)
        {
            ThrowIfDisposed();
            if ((uint)frameIndex >= (uint)FrameCount)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            lock (_readGate)
            {
                int position = _frameOffsets[frameIndex];
                if (position <= 0 || position >= _wil.Length)
                    throw new InvalidDataException($"WIX entry {frameIndex} has no valid WIL frame offset.");

                byte[] info = ReadAt(_wil, position, _frameInfoSize);
                int width = ReadInt16(info, 0);
                int height = ReadInt16(info, 2);
                short offsetX = ReadInt16(info, 4);
                short offsetY = ReadInt16(info, 6);

                if (width <= 0 || height <= 0 || width > MaximumFrameDimension || height > MaximumFrameDimension ||
                    (long)width * height > 16_777_216)
                    throw new InvalidDataException($"Invalid or oversized WIL frame dimensions at {frameIndex}: {width}x{height}.");

                int stride = dwordAlignedRows ? checked((width + 3) & ~3) : width;
                int byteCount = checked(stride * height);
                byte[] indexed = ReadAt(_wil, checked((long)position + _frameInfoSize), byteCount);
                byte[] rgba = new byte[checked(width * height * 4)];

                for (int y = 0; y < height; y++)
                {
                    int sourceY = reverseRows ? height - 1 - y : y;
                    int sourceRow = sourceY * stride;
                    int targetRow = y * width * 4;

                    for (int x = 0; x < width; x++)
                    {
                        int paletteIndex = indexed[sourceRow + x];
                        int paletteOffset = paletteIndex * 4;
                        int target = targetRow + x * 4;

                        if (paletteIndex == 0)
                        {
                            rgba[target + 3] = 0;
                        }
                        else
                        {
                            // TRGBQuad memory order is B,G,R,reserved.
                            rgba[target] = _palette[paletteOffset + 2];
                            rgba[target + 1] = _palette[paletteOffset + 1];
                            rgba[target + 2] = _palette[paletteOffset];
                            rgba[target + 3] = 255;
                        }
                    }
                }

                return new LegacyMir2WilFrame(width, height, offsetX, offsetY, rgba);
            }
        }

        private static void ValidateCount(int count, string name)
        {
            if (count < 0 || count > 10_000_000)
                throw new InvalidDataException($"Invalid {name}: {count}.");
        }

        private static int ReadInt32(byte[] data, int offset) =>
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));

        private static short ReadInt16(byte[] data, int offset) =>
            BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2));

        private static byte[] ReadAt(Stream stream, long offset, int count)
        {
            if (offset < 0 || count < 0 || offset > stream.Length || stream.Length - offset < count)
                throw new InvalidDataException("Unexpected end of WIL/WIX stream.");
            byte[] buffer = new byte[count];
            stream.Position = offset;
            ReadExactly(stream, buffer, 0, count);
            return buffer;
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0) throw new EndOfStreamException();
                total += read;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LegacyMir2WilReader));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_leaveOpen)
            {
                _wil.Dispose();
                _wix?.Dispose();
            }
        }
    }

    public sealed class LegacyMir2WilFrame
    {
        public int Width { get; }
        public int Height { get; }
        public short OffsetX { get; }
        public short OffsetY { get; }
        public byte[] Rgba { get; }

        public LegacyMir2WilFrame(int width, int height, short offsetX, short offsetY, byte[] rgba)
        {
            Width = width;
            Height = height;
            OffsetX = offsetX;
            OffsetY = offsetY;
            Rgba = rgba ?? throw new ArgumentNullException(nameof(rgba));
        }
    }
}
