using NAudio.Wave;
using NAudio.Wave.SampleProviders;
namespace PowderGif;

// Gallery copies use a relative file name. External selections are absolute.
public sealed record SoundTrack(string Source, string Name, float Volume = 1, bool Loop = false);

// Use the same stereo PCM stream for local preview and SCD export.
sealed class AudioSource : IDisposable
{
    readonly Stack<IDisposable> resources = new();
    public VolumeSampleProvider Gain { get; private set; } = null!;
    public IWaveProvider Pcm { get; private set; } = null!;

    T Own<T>(T value) where T : IDisposable { resources.Push(value); return value; }
    public void Dispose() { while (resources.TryPop(out var item)) item.Dispose(); }

    public static AudioSource Open(string path)
    {
        var audio = new AudioSource();
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) throw new FileNotFoundException(L.T("找不到音频文件，请重新选择。", "Audio file missing. Select it again."));
            if (file.Length > 256L * 1024 * 1024) throw new InvalidDataException(L.T("音频不能超过 256 MB。", "Audio must be 256 MB or smaller."));
            ISampleProvider samples = file.Extension.ToLowerInvariant() switch
            {
                ".scd" => audio.Scd(File.ReadAllBytes(path)),
                ".ogg" => new Vorbis(audio.Own(new NVorbis.VorbisReader(path))),
                ".mp3" or ".flac" or ".aac" or ".m4a" or ".wav" =>
                    audio.Own(new MediaFoundationReader(path)).ToSampleProvider(),
                _ => throw Unsupported()
            };
            if (samples.WaveFormat.Channels == 1) samples = new MonoToStereoSampleProvider(samples);
            if (samples.WaveFormat.Channels != 2 || samples.WaveFormat.SampleRate is < 8000 or > 192000) throw Unsupported();
            if (samples.WaveFormat.SampleRate != 48000) samples = new WdlResamplingSampleProvider(samples, 48000);
            audio.Gain = new VolumeSampleProvider(samples);
            audio.Pcm = new SampleToWaveProvider16(audio.Gain);
            return audio;
        }
        catch { audio.Dispose(); throw; }
    }

    sealed class Vorbis(NVorbis.VorbisReader reader) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);
        public int Read(float[] buffer, int offset, int count) => reader.ReadSamples(buffer, offset, count);
    }

    static InvalidDataException Unsupported() => new(L.T(
        "不支持此音频。请选择单声道或双声道文件，SCD 仅支持单轨、无内循环的 MS-ADPCM 或未加密 Vorbis。",
        "Unsupported audio. Use mono or stereo. SCD requires a single non-looping MS-ADPCM or unencrypted Vorbis track."));

    ISampleProvider Scd(byte[] data)
    {
        if (data.Length < 96 || !data.AsSpan(0, 8).SequenceEqual("SEDBSSCF"u8) ||
            BitConverter.ToUInt16(data, 48) != 1 || BitConverter.ToUInt16(data, 52) != 1) throw Unsupported();
        int Int(int at) => at >= 0 && at <= data.Length - 4 ? BitConverter.ToInt32(data, at) : throw Unsupported();
        int offset = Int(Int(60));
        if (offset < 64 || offset > data.Length - 32) throw Unsupported();
        int length = Int(offset), extra = Int(offset + 24);
        if (length <= 0 || extra < 0 || extra > data.Length - offset - 32 || Int(offset + 20) != 0) throw Unsupported();
        int start = offset + 32 + extra;
        if (length > data.Length - start) throw Unsupported();
        if (Int(offset + 12) == 6 && extra >= 32 && BitConverter.ToUInt16(data, offset + 32) == 0)
        {
            int header = Int(offset + 52);
            // Powder desktop stores the full Ogg stream in the payload (header = 0).
            if (header < 0 || header > extra - 32 || !data.AsSpan(start - header, header + length).StartsWith("OggS"u8)) throw Unsupported();
            var ogg = Own(new MemoryStream(data, start - header, header + length, false));
            return new Vorbis(Own(new NVorbis.VorbisReader(ogg, false)));
        }
        if (Int(offset + 12) != 12 || extra < 50) throw Unsupported();
        // Standard Microsoft ADPCM WAVEFORMATEX with the seven predictor pairs.
        var fmt = data.AsSpan(offset + 32, 50);
        int channels = BitConverter.ToUInt16(fmt[2..]), align = BitConverter.ToUInt16(fmt[12..]);
        if (BitConverter.ToUInt16(fmt) != 2 || channels is < 1 or > 2 ||
            BitConverter.ToInt32(fmt[4..]) is < 8000 or > 192000 ||
            BitConverter.ToUInt16(fmt[14..]) != 4 || BitConverter.ToUInt16(fmt[16..]) != 32 ||
            BitConverter.ToUInt16(fmt[20..]) != 7 || align <= channels * 7 || length % align != 0 ||
            BitConverter.ToUInt16(fmt[18..]) != (align - channels * 7) * 2 / channels + 2) throw Unsupported();
        var wav = Own(new MemoryStream(length + 78));
        using (var writer = new BinaryWriter(wav, System.Text.Encoding.ASCII, true))
        {
            writer.Write("RIFF"u8); writer.Write(length + 70); writer.Write("WAVEfmt "u8);
            writer.Write(50); writer.Write(fmt); writer.Write("data"u8); writer.Write(length);
            writer.Write(data, start, length);
        }
        wav.Position = 0;
        var reader = Own(new WaveFileReader(wav));
        return Own(WaveFormatConversionStream.CreatePcmStream(reader)).ToSampleProvider();
    }
}

sealed class AudioPreview : IDisposable
{
    readonly CancellationTokenSource stop = new();
    public volatile float Volume;
    public volatile bool Loop;
    public Task Playback { get; }

    public AudioPreview(string path, SoundTrack track)
    {
        Volume = track.Volume;
        Loop = track.Loop;
        var token = stop.Token;
        Playback = Task.Run(async () =>
        {
            do
            {
                token.ThrowIfCancellationRequested();
                using var source = AudioSource.Open(path);
                source.Gain.Volume = Volume;
                using var output = new WaveOutEvent { DesiredLatency = 120 };
                var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                output.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception != null) ended.TrySetException(e.Exception);
                    else ended.TrySetResult();
                };
                output.Init(source.Pcm);
                token.ThrowIfCancellationRequested();
                output.Play();
                try
                {
                    while (!ended.Task.IsCompleted)
                    {
                        source.Gain.Volume = Volume;
                        await Task.WhenAny(ended.Task, Task.Delay(40, token));
                        token.ThrowIfCancellationRequested();
                    }
                    await ended.Task;
                }
                finally { output.Stop(); }
            } while (Loop);
        }, token);
    }

    int disposed;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        Playback.ContinueWith(t => { _ = t.Exception; stop.Dispose(); });
    }
}
