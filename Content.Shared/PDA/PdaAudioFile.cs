using System.Buffers.Binary;
using System.IO;

namespace Content.Shared.PDA;

/// <summary>Inspects audio headers and bounds decoded size before any samples are allocated.</summary>
public static class PdaAudioFile
{
    private const int MaxFileSize = 64 * 1024 * 1024;
    private const int MaxSeconds = 600;
    private const int MaxRate = 96000;
    private const int MaxVorbisSamples = 48000 * MaxSeconds * 2;

    public static PdaAudioInfo Inspect(Stream file)
    {
        if (!file.CanSeek || file.Length is < 12 or > MaxFileSize)
            throw new InvalidDataException();

        Span<byte> signature = new byte[4];
        file.Position = 0;
        file.ReadExactly(signature);
        file.Position = 0;
        if (HasPrefix(signature, "OggS"))
            return ReadVorbis(file);
        if (HasPrefix(signature, "RIFF"))
            return ReadWave(file);
        throw new InvalidDataException();
    }

    private static PdaAudioInfo ReadWave(Stream file)
    {
        Span<byte> riff = new byte[12];
        file.ReadExactly(riff);
        var end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(riff[4..]);
        if (!HasPrefix(riff[8..], "WAVE") || end > file.Length)
            throw new InvalidDataException();

        int channels = 0, rate = 0, bits = 0;
        Span<byte> chunk = new byte[8];
        Span<byte> format = new byte[16];
        while (file.Position + chunk.Length <= end)
        {
            file.ReadExactly(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var next = file.Position + size + (size & 1);
            if (next > end)
                throw new InvalidDataException();

            if (HasPrefix(chunk, "fmt "))
            {
                if (size < format.Length)
                    throw new InvalidDataException();

                file.ReadExactly(format);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
                if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1 ||
                    channels is < 1 or > 2 || rate is < 8000 or > MaxRate || bits is not (8 or 16) ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[12..]) != channels * (bits / 8))
                    throw new InvalidDataException();
            }
            else if (HasPrefix(chunk, "data"))
            {
                var bytesPerFrame = channels * (bits / 8);
                if (bytesPerFrame == 0 || size == 0 || size % bytesPerFrame != 0 ||
                    size / bytesPerFrame > rate * MaxSeconds)
                    throw new InvalidDataException();
                return new PdaAudioInfo(false, (float) (size / bytesPerFrame / (double) rate), channels, rate, bits, (int) size);
            }

            file.Position = next;
        }

        throw new InvalidDataException();
    }

    private static PdaAudioInfo ReadVorbis(Stream file)
    {
        // The engine allocates PCM from the Ogg granule count, so bound it before decoding.
        Span<byte> page = new byte[27];
        Span<byte> segments = new byte[255];
        Span<byte> identification = new byte[16];
        uint? serial = null;
        var maxFrames = 0;
        var rate = 0;
        var channels = 0;
        var lastGranule = 0L;
        var ended = false;
        while (file.Position < file.Length)
        {
            file.ReadExactly(page);
            if (!HasPrefix(page, "OggS") || page[4] != 0 || ended)
                throw new InvalidDataException();

            var pageSerial = BinaryPrimitives.ReadUInt32LittleEndian(page[14..]);
            var lacing = segments[..page[26]];
            file.ReadExactly(lacing);
            var length = 0;
            foreach (var segment in lacing)
                length += segment;
            var next = file.Position + length;
            if (next > file.Length)
                throw new InvalidDataException();

            if (serial == null)
            {
                if ((page[5] & 2) == 0 || lacing.IsEmpty || lacing[0] < identification.Length)
                    throw new InvalidDataException();

                file.ReadExactly(identification);
                rate = BinaryPrimitives.ReadInt32LittleEndian(identification[12..]);
                channels = identification[11];
                if (identification[0] != 1 || !HasPrefix(identification[1..], "vorbis") ||
                    channels is < 1 or > 2 || rate is < 8000 or > MaxRate)
                    throw new InvalidDataException();
                maxFrames = Math.Min(rate * MaxSeconds, MaxVorbisSamples / channels);
                serial = pageSerial;
            }
            else if (serial != pageSerial || (page[5] & 2) != 0)
                throw new InvalidDataException();

            var granule = BinaryPrimitives.ReadInt64LittleEndian(page[6..]);
            if (granule > maxFrames || granule < -1)
                throw new InvalidDataException();
            if (granule >= 0)
                lastGranule = granule;
            ended = (page[5] & 4) != 0;
            file.Position = next;
        }

        if (!ended || lastGranule == 0)
            throw new InvalidDataException();
        file.Position = 0;
        return new PdaAudioInfo(true, (float) (lastGranule / (double) rate), channels, rate, 0, 0);
    }

    private static bool HasPrefix(ReadOnlySpan<byte> data, string prefix)
    {
        for (var i = 0; i < prefix.Length; i++)
        {
            if (data[i] != prefix[i])
                return false;
        }
        return true;
    }
}

public readonly record struct PdaAudioInfo(bool Vorbis, float Seconds, int Channels, int Rate, int Bits, int DataBytes);
