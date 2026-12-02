using System.Buffers.Binary;
using System.IO;
using Content.Shared.PDA;
using Robust.Client.Audio;

namespace Content.Client.PDA;

internal static class PdaLocalAudio
{
    public static AudioStream Load(IAudioManager audio, Stream file)
    {
        var info = PdaAudioFile.Inspect(file);
        if (info.Vorbis)
            return audio.LoadAudioOggVorbis(new BorrowedStream(file));

        var bytesPerSample = info.Bits / 8;
        var samples = new short[info.DataBytes / bytesPerSample];
        Span<byte> buffer = new byte[4096];
        for (var i = 0; i < samples.Length;)
        {
            var count = Math.Min(samples.Length - i, buffer.Length / bytesPerSample);
            var bytes = buffer[..(count * bytesPerSample)];
            file.ReadExactly(bytes);
            for (var sample = 0; sample < count; sample++, i++)
                samples[i] = info.Bits == 8 ? (short) ((bytes[sample] - 128) << 8)
                    : BinaryPrimitives.ReadInt16LittleEndian(bytes[(sample * 2)..]);
        }

        return audio.LoadAudioRaw(samples, info.Channels, info.Rate);
    }

    // The Vorbis decoder may dispose its input. Import still needs the original stream to save a copy.
    private sealed class BorrowedStream(Stream source) : Stream
    {
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => source.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
