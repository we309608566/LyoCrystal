using System;
using System.Buffers.Binary;
using System.IO;

namespace MonoShare.MirGraphics
{
    /// <summary>
    /// Reader for the classic Delphi Mir2 WIL/WIX layout used by lzxsz/MIR2.
    /// This is intentionally separate from MLibrary: MLibrary reads Crystal's
    /// versioned .Lib container, not the original .Wil/.Wix pair.
    /// </summary>
    public sealed class LegacyMir2WilReader : IDisposable
    {
        private const int LegacyHeaderSize = 56;
        private const int CurrentHeaderSize = 60;
        private const int PaletteEntryCount = 256;
        private const int PaletteEntrySize = 4;
        private const int PaletteByteLength = PaletteEntryCount * PaletteEntrySize;
        private const int MaximumFrameDimension = 8192;

        private readonly Stream _wil;
        private readonly Stream _wix;
        private readonly bool _leaveOpen;
        private readonly object _wilReadGate = new object();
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
            : this(OpenPair(wilPath))
        {
        }

        private LegacyMir2WilReader((Stream Wil, Stream Wix) streams)
            : this(streams.Wil, streams.Wix, leaveOpen: false)
        {
        }

        private static (Stream Wil, Stream Wix) OpenPair(string wilPath)
        {
            if (string.IsNullOrWhiteSpace(wilPath))
                throw new ArgumentException("A WIL path is required.", nameof(wilPath));

            Stream wil = File.Open(wilPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            try
            {
                string wixPath = ResolveIndexPath(wilPath);
                Stream wix = File.Open(wixPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return (wil, wix);
            }
            catch
            {
                wil.Dispose();
                throw;
            }
        }

        private static string ResolveIndexPath(string wilPath)
        {
            string upper = Path.ChangeExtension(wilPath, ".WIX");
            if (File.Exists(upper))
                return upper;

            string lower = Path.ChangeExtension(wilPath, ".wix");
            if (File.Exists(lower))
                return lower;

            string titleCase = Path.ChangeExtension(wilPath, ".Wix");
            if (File.Exists(titleCase))
                return titleCase;

            throw new FileNotFoundException("The WIX index file matching the WIL file was not found.", upper);
        }

        public LegacyMir2WilReader(Stream wilStream, Stream wixStream, bool leaveOpen = true)
        {
            _wil = wilStream ?? throw new ArgumentNullException(nameof(wilStream));
            _wix = wixStream ?? throw new ArgumentNullException(nameof(wixStream));
            _leaveOpen = leaveOpen;

            if (!_wil.CanRead || !_wil.CanSeek)
                throw new ArgumentException("WIL stream must be readable and seekable.", nameof(wilStream));
            if (!_wix.CanRead || !_wix.CanSeek)
                throw new ArgumentException("WIX stream must be readable and seekable.", nameof(wixStream));

            byte[] wilHeader = ReadAt(_wil, 0, CurrentHeaderSize);
            ImageCount = ReadInt32(wilHeader, 44);
            ColorCount = ReadInt32(wilHeader, 48);
            DeclaredPaletteSize = ReadInt32(wilHeader, 52);

            // The original TWMImages.Initialize reads the 60-byte record first,
            // then treats VerFlag == 0 as the older 56-byte header.
            UsesLegacyHeader = ReadInt32(wilHeader, 56) == 0;
            _frameInfoSize = UsesLegacyHeader ? 8 : 12;

            ValidateCount(ImageCount, "WIL image count");

            _palette = ReadAt(_wil, HeaderSize, PaletteByteLength);

            int wixHeaderSize = UsesLegacyHeader ? 48 : 52;
            byte[] wixHeader = ReadAt(_wix, 0, wixHeaderSize);
            IndexCount = ReadInt32(wixHeader, 44);
            ValidateCount(IndexCount, "WIX index count");

            long indexBytes = checked((long)IndexCount * sizeof(int));
            if (_wix.Length - wixHeaderSize < indexBytes)
                throw new InvalidDataException("WIX index table is truncated.");

            _frameOffsets = new int[IndexCount];
            _wix.Position = wixHeaderSize;
            byte[] indexBuffer = new byte[sizeof(int)];
            for (int i = 0; i < IndexCount; i++)
            {
                ReadExactly(_wix, indexBuffer, 0, indexBuffer.Length);
                int position = ReadInt32(indexBuffer, 0);
                if (position < 0 || position >= _wil.Length)
                    throw new InvalidDataException($"WIX frame offset {i} is outside the WIL file.");
                _frameOffsets[i] = position;
            }
        }

        /// <summary>
        /// Decodes one indexed frame into top-down RGBA8888 pixels.
        /// The default row layout follows the cached DirectDraw path in WIL.pas:
        /// DWORD-aligned 8-bit rows, copied in reverse row order.
        /// </summary>
        public LegacyMir2WilFrame ReadFrame(
            int frameIndex,
            bool dwordAlignedRows = true,
            bool reverseRows = true)
        {
            ThrowIfDisposed();
            if ((uint)frameIndex >= (uint)FrameCount)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            lock (_wilReadGate)
            {
                long framePosition = _frameOffsets[frameIndex];
                byte[] info = ReadAt(_wil, framePosition, _frameInfoSize);

                int width = ReadInt16(info, 0);
                int height = ReadInt16(info, 2);
                short offsetX = ReadInt16(info, 4);
                short offsetY = ReadInt16(info, 6);

                if (width <= 0 || height <= 0 ||
                    width > MaximumFrameDimension || height > MaximumFrameDimension)
                    throw new InvalidDataException($"Invalid WIL frame dimensions at index {frameIndex}: {width}x{height}.");

                int rowStride = dwordAlignedRows ? checked((width + 3) & ~3) : width;
                int sourceLength = checked(rowStride * height);
                long pixelOffset = checked(framePosition + _frameInfoSize);
                if (pixelOffset > _wil.Length || _wil.Length - pixelOffset < sourceLength)
                    throw new InvalidDataException($"WIL pixel data is truncated at frame {frameIndex}.");

                byte[] source = ReadAt(_wil, pixelOffset, sourceLength);
                byte[] rgba = new byte[checked(width * height * 4)];

                for (int y = 0; y < height; y++)
                {
                    int sourceY = reverseRows ? height - 1 - y : y;
                    int sourceRow = sourceY * rowStride;
                    int targetRow = y * width * 4;

                    for (int x = 0; x < width; x++)
                    {
                        byte paletteIndex = source[sourceRow + x];
                        int paletteOffset = paletteIndex * PaletteEntrySize;
                        int target = targetRow + x * 4;

                        // Delphi's TRGBQuad is stored B,G,R,reserved. The original
                        // DirectDraw surface marks palette index 0 transparent.
                        if (paletteIndex == 0)
                        {
                            rgba[target] = 0;
                            rgba[target + 1] = 0;
                            rgba[target + 2] = 0;
                            rgba[target + 3] = 0;
                        }
                        else
                        {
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

        private static void ValidateCount(int count, string field)
        {
            if (count < 0 || count > 10_000_000)
                throw new InvalidDataException($"Invalid {field}: {count}.");
        }

        private static int ReadInt32(byte[] bytes, int offset) =>
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)));

        private static short ReadInt16(byte[] bytes, int offset) =>
            BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, sizeof(short)));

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
                if (read <= 0)
                    throw new EndOfStreamException();
                total += read;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(LegacyMir2WilReader));
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (!_leaveOpen)
            {
                _wil.Dispose();
                _wix.Dispose();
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
