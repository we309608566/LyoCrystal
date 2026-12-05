using System.Buffers.Binary;
using MonoShare.MirGraphics;

static class Program
{
    static int Main()
    {
        try
        {
            VerifyPair(legacy: true);
            VerifyPair(legacy: false);
            VerifyTruncatedIndex();
            Console.WriteLine("PASS: legacy/current WIL-WIX fixtures and truncated-index rejection");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void VerifyPair(bool legacy)
    {
        int wilHeader = legacy ? 56 : 60;
        int wixHeader = legacy ? 48 : 52;
        int infoSize = legacy ? 8 : 12;
        const int paletteSize = 1024;
        int frameOffset = wilHeader + paletteSize;

        byte[] wil = new byte[frameOffset + infoSize + 4];
        WriteInt32(wil, 44, 1); // ImageCount
        WriteInt32(wil, 48, 256); // ColorCount
        WriteInt32(wil, 52, paletteSize);
        if (!legacy) WriteInt32(wil, 56, 1); // non-zero VerFlag

        // Palette index 1 -> BGRA (10,20,30,0), converted to RGBA.
        wil[wilHeader + 4] = 10;
        wil[wilHeader + 5] = 20;
        wil[wilHeader + 6] = 30;

        WriteInt16(wil, frameOffset, 1);
        WriteInt16(wil, frameOffset + 2, 1);
        WriteInt16(wil, frameOffset + 4, 2);
        WriteInt16(wil, frameOffset + 6, 3);
        // The DX path reads DWORD-aligned rows; one pixel occupies four bytes.
        wil[frameOffset + infoSize] = 1;

        byte[] wix = new byte[wixHeader + 4];
        WriteInt32(wix, 44, 1); // IndexCount
        if (!legacy) WriteInt32(wix, 48, 1); // VerFlag
        WriteInt32(wix, wixHeader, frameOffset);

        using var wilStream = new MemoryStream(wil, writable: false);
        using var wixStream = new MemoryStream(wix, writable: false);
        using var reader = new LegacyMir2WilReader(wilStream, wixStream);
        if (reader.UsesLegacyHeader != legacy)
            throw new Exception($"Wrong header selection for legacy={legacy}.");
        if (reader.HeaderSize != wilHeader || reader.FrameCount != 1)
            throw new Exception("Header size or frame count mismatch.");

        LegacyMir2WilFrame frame = reader.ReadFrame(0);
        if (frame.Width != 1 || frame.Height != 1 || frame.OffsetX != 2 || frame.OffsetY != 3)
            throw new Exception("Frame metadata mismatch.");
        byte[] expected = { 30, 20, 10, 255 };
        if (!frame.Rgba.SequenceEqual(expected))
            throw new Exception("Palette conversion or pixel decode mismatch.");
    }

    private static void VerifyTruncatedIndex()
    {
        byte[] wil = new byte[56 + 1024];
        WriteInt32(wil, 44, 0);
        WriteInt32(wil, 48, 256);
        WriteInt32(wil, 52, 1024);
        byte[] wix = new byte[48];
        WriteInt32(wix, 44, 1); // one index promised, no DWORD follows
        using var wilStream = new MemoryStream(wil, writable: false);
        using var wixStream = new MemoryStream(wix, writable: false);
        try
        {
            using var ignored = new LegacyMir2WilReader(wilStream, wixStream);
            throw new Exception("Truncated WIX index table was accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }

    private static void WriteInt32(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset, 4), value);

    private static void WriteInt16(byte[] data, int offset, short value) =>
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset, 2), value);
}
