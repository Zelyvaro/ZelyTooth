using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ZelyTooth;

/// <summary>
/// Son du PC vers l'enceinte Bluetooth du téléphone. Capture en boucle (loopback WASAPI) de la sortie par défaut,
/// au rythme du moteur audio de Windows (un paquet toutes les 10 ms, réveil par événement) : chaque paquet part
/// dès qu'il est capturé, mixé en stéréo 16 bits. La sortie du PC est coupée pendant ce temps (la capture, elle,
/// continue : vérifié le 2026-12-24) pour que le son ne sorte que sur l'enceinte ; le volume du PC est appliqué
/// aux échantillons, donc les touches de volume règlent l'enceinte. Coupure remise à la fin, ou au lancement
/// suivant si ZelyTooth a été arrêté net (<see cref="Recover"/>).
/// </summary>
sealed class PcAudio : IDisposable
{
    public const byte MsgStart = 13, MsgData = 14, MsgStop = 15;
    /// <summary>Le téléphone refuse les messages de plus de 4096 octets.</summary>
    const int MaxPayload = 4000;
    static readonly string MutedFile = Path.Combine(Updater.Dir, "son-coupe.txt");
    /// <summary>ZELYTOOTH_AUDIO_STATS=1 : retard de capture noté dans son-stats.txt (mesures).</summary>
    static readonly bool Stats = Environment.GetEnvironmentVariable("ZELYTOOTH_AUDIO_STATS") == "1";

    /// <summary>Envoie un message au téléphone : type, contenu.</summary>
    readonly Action<byte, ReadOnlyMemory<byte>> _send;
    readonly Thread _thread;
    volatile bool _stop;

    public PcAudio(Action<byte, ReadOnlyMemory<byte>> send)
    {
        _send = send;
        _thread = new Thread(Run) { Name = "ZelyTooth son", IsBackground = true, Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <summary>Sortie restée coupée par un ZelyTooth arrêté net : on la rallume.</summary>
    public static void Recover()
    {
        try
        {
            if (!File.Exists(MutedFile)) return;
            string id = File.ReadAllText(MutedFile).Trim();
            File.Delete(MutedFile);
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(id);
            dev.AudioEndpointVolume.Mute = false;
        }
        catch { }
    }

    void Run()
    {
        timeBeginPeriod(1);
        try
        {
            while (!_stop)
            {
                try { Capture(); }
                catch (Exception e)
                {
                    Debug.WriteLine("son du PC : " + e.Message);
                    for (int i = 0; i < 10 && !_stop; i++) Thread.Sleep(100);
                }
            }
        }
        finally { timeEndPeriod(1); }
    }

    /// <summary>Capture la sortie par défaut jusqu'à l'arrêt ou jusqu'à ce qu'elle change.</summary>
    void Capture()
    {
        using var en = new MMDeviceEnumerator();
        using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var vol = dev.AudioEndpointVolume;
        using var ev = new AutoResetEvent(false);
        var client = dev.AudioClient;
        var f = client.MixFormat;
        bool evented = true;
        try
        {
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback,
                200_000, 0, f, Guid.Empty);
            client.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle());
        }
        catch
        {
            // Événements refusés en boucle : relève toutes les 2 ms.
            client.Dispose();
            client = dev.AudioClient;
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, 200_000, 0, f, Guid.Empty);
            evented = false;
        }

        bool weMuted = false;
        var stats = Stats ? new CaptureStats() : null;
        try
        {
            using var cap = client.AudioCaptureClient;
            var start = new byte[4];
            BitConverter.TryWriteBytes(start, f.SampleRate);
            _send(MsgStart, start);
            client.Start();
            if (!vol.Mute)
            {
                vol.Mute = true;
                weMuted = true;
                try { Directory.CreateDirectory(Updater.Dir); File.WriteAllText(MutedFile, dev.ID); } catch { }
            }

            var mixer = new Mixer(f);
            float gain = Gain(vol);
            var clock = Stopwatch.StartNew();
            long nextGain = 250, nextDevice = 2000;
            byte[] raw = new byte[f.AverageBytesPerSecond / 10];
            while (!_stop)
            {
                ev.WaitOne(evented ? 50 : 2);
                int frames;
                while (!_stop && cap.GetNextPacketSize() > 0)
                {
                    IntPtr p = cap.GetBuffer(out frames, out var flags, out _, out long qpc);
                    int bytes = frames * f.BlockAlign;
                    bool silent = (flags & AudioClientBufferFlags.Silent) != 0;
                    if (!silent)
                    {
                        if (raw.Length < bytes) raw = new byte[bytes];
                        Marshal.Copy(p, raw, 0, bytes);
                    }
                    cap.ReleaseBuffer(frames);
                    stats?.Add(qpc);
                    mixer.Mix(silent ? null : raw, frames, gain, _send);
                }
                long now = clock.ElapsedMilliseconds;
                if (now >= nextGain) { gain = Gain(vol); nextGain = now + 250; }
                if (now >= nextDevice)
                {
                    nextDevice = now + 2000;
                    stats?.Save(f);
                    using var current = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (current.ID != dev.ID) return; // nouvelle sortie : on recommence dessus
                }
            }
        }
        finally
        {
            try { client.Stop(); } catch { }
            client.Dispose();
            if (weMuted)
            {
                try { vol.Mute = false; } catch { }
                try { File.Delete(MutedFile); } catch { }
            }
        }
    }

    /// <summary>Volume du PC en gain linéaire : les touches de volume règlent l'enceinte.</summary>
    static float Gain(AudioEndpointVolume v)
    {
        try { return (float)Math.Pow(10, v.MasterVolumeLevel / 20.0); }
        catch { return 1; }
    }

    /// <summary>Paquet de Windows → stéréo 16 bits, envoyé aussitôt (découpé sous 4000 octets).</summary>
    sealed class Mixer
    {
        readonly int _ch, _bytes, _frame;
        readonly bool _float;
        readonly byte[] _out = new byte[MaxPayload];
        int _len;

        public Mixer(WaveFormat f)
        {
            _ch = f.Channels;
            _bytes = f.BitsPerSample / 8;
            _frame = f.BlockAlign;
            _float = f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && _bytes == 4);
        }

        public void Mix(byte[]? b, int frames, float gain, Action<byte, ReadOnlyMemory<byte>> send)
        {
            for (int i = 0; i < frames; i++)
            {
                float l = 0, r = 0;
                if (b != null)
                {
                    int p = i * _frame;
                    float S(int c)
                    {
                        int o = p + c * _bytes;
                        return _float ? BitConverter.ToSingle(b, o)
                            : _bytes == 2 ? BitConverter.ToInt16(b, o) / 32768f
                            : _bytes == 3 ? ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f
                            : BitConverter.ToInt32(b, o) / 2147483648f;
                    }
                    if (_ch == 1) l = r = S(0);
                    else
                    {
                        l = S(0); r = S(1);
                        // Ordre Windows : AvG, AvD, centre, caisson, arrière G/D, côtés G/D. Le caisson est laissé de côté.
                        if (_ch >= 3) { float c = S(2) * 0.707f; l += c; r += c; }
                        if (_ch >= 6) { l += S(4) * 0.707f; r += S(5) * 0.707f; }
                        if (_ch >= 8) { l += S(6) * 0.707f; r += S(7) * 0.707f; }
                    }
                }
                Put(l * gain); Put(r * gain);
                if (_len + 4 > MaxPayload) Flush(send);
            }
            Flush(send);
        }

        void Put(float v)
        {
            int s = (int)(Math.Clamp(v, -1f, 1f) * 32767);
            _out[_len++] = (byte)s;
            _out[_len++] = (byte)(s >> 8);
        }

        void Flush(Action<byte, ReadOnlyMemory<byte>> send)
        {
            if (_len == 0) return;
            send(MsgData, _out.AsMemory(0, _len));
            _len = 0;
        }
    }

    /// <summary>Retard entre la capture par Windows et l'envoi au téléphone.</summary>
    sealed class CaptureStats
    {
        readonly System.Collections.Generic.List<double> _ms = new();

        public void Add(long qpc100ns)
        {
            double now = Stopwatch.GetTimestamp() * 1e7 / Stopwatch.Frequency;
            _ms.Add((now - qpc100ns) / 10_000.0);
        }

        public void Save(WaveFormat f)
        {
            if (_ms.Count == 0) return;
            _ms.Sort();
            double P(double q) => _ms[Math.Min(_ms.Count - 1, (int)(q * _ms.Count))];
            string line = $"{DateTime.Now:HH:mm:ss} {f.SampleRate} Hz {f.Channels} voies : capture médiane {P(0.5):0.0} ms, p90 {P(0.9):0.0}, max {_ms[^1]:0.0} ({_ms.Count} paquets)";
            try { File.AppendAllText(Path.Combine(Updater.Dir, "son-stats.txt"), line + Environment.NewLine); } catch { }
            _ms.Clear();
        }
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _thread.Join(2000);
        try { _send(MsgStop, ReadOnlyMemory<byte>.Empty); } catch { }
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
}
