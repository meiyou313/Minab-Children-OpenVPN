using System.IO;
using System.Media;
using System.Text;

namespace MinabOpenVPN.Services;

public static class ConnectionSoundPlayer
{
    private const int SampleRate = 44100;
    private static readonly object CacheLock = new();
    private static byte[]? _connectWav;
    private static byte[]? _disconnectWav;

    public static void Play(bool connected)
    {
        try
        {
            var wav = GetCachedWav(connected);
            _ = Task.Run(() =>
            {
                try
                {
                    using var ms = new MemoryStream(wav, writable: false);
                    using var player = new SoundPlayer(ms);
                    player.PlaySync();
                }
                catch
                {
                }
            });
        }
        catch
        {
        }
    }

    public static byte[] BuildChimeWav(bool connected)
    {
        return connected
            ? SynthesizeTwoToneChime(
                freq1: 523.25, dur1Sec: 0.105,
                freq2: 783.99, offset2Sec: 0.090, dur2Sec: 0.155,
                gain: 0.25)
            : SynthesizeTwoToneChime(
                freq1: 659.25, dur1Sec: 0.100,
                freq2: 493.88, offset2Sec: 0.085, dur2Sec: 0.145,
                gain: 0.23);
    }

    private static byte[] GetCachedWav(bool connected)
    {
        lock (CacheLock)
        {
            if (connected)
            {
                _connectWav ??= BuildChimeWav(true);
                return _connectWav;
            }
            _disconnectWav ??= BuildChimeWav(false);
            return _disconnectWav;
        }
    }

    private static byte[] SynthesizeTwoToneChime(
        double freq1,
        double dur1Sec,
        double freq2,
        double offset2Sec,
        double dur2Sec,
        double gain)
    {
        double totalSec = offset2Sec + dur2Sec;
        int totalSamples = (int)Math.Round(SampleRate * totalSec);
        int dataBytes = totalSamples * 2;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        // Standard 16-bit mono PCM WAV header
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / SampleRate;
            double sample = 0.0;

            if (t < dur1Sec)
                sample += ToneSample(t, dur1Sec, freq1);
            if (t >= offset2Sec && t < offset2Sec + dur2Sec)
                sample += ToneSample(t - offset2Sec, dur2Sec, freq2);

            double clamped = Math.Clamp(sample * gain, -0.98, 0.98);
            short pcm = (short)Math.Round(clamped * short.MaxValue);
            bw.Write(pcm);
        }

        bw.Flush();
        return ms.ToArray();
    }

    private static double ToneSample(double t, double dur, double freq)
    {
        const double attackSec = 0.012;
        double attack = t < attackSec ? 0.5 * (1.0 - Math.Cos(Math.PI * t / attackSec)) : 1.0;
        double decay = Math.Exp(-5.2 * (t / dur));
        double tail = t > dur - 0.015 ? Math.Clamp((dur - t) / 0.015, 0.0, 1.0) : 1.0;
        double fundamental = Math.Sin(2.0 * Math.PI * freq * t);
        double overtone = 0.18 * Math.Sin(2.0 * Math.PI * (freq * 2.0) * t);
        return (fundamental + overtone) * attack * decay * tail;
    }
}
