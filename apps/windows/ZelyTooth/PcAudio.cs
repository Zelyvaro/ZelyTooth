using System;
using System.IO;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ZelyTooth;

/// <summary>
/// Son du PC vers l'enceinte Bluetooth du téléphone. Capture en boucle (loopback WASAPI) de la sortie par défaut,
/// mixée en stéréo 16 bits par paquets de 10 ms. La sortie du PC est coupée pendant ce temps (la capture, elle,
/// continue : vérifié le 2026-12-24) pour que le son ne sorte que sur l'enceinte ; le volume du PC est appliqué
/// aux échantillons, donc les touches de volume règlent l'enceinte. Coupure remise à la fin, ou au lancement
/// suivant si ZelyTooth a été arrêté net (<see cref="Recover"/>).
/// </summary>
sealed class PcAudio : IDisposable
{
    public const byte MsgStart = 13, MsgData = 14, MsgStop = 15;
    static readonly string MutedFile = Path.Combine(Updater.Dir, "son-coupe.txt");

    /// <summary>Envoie un message au téléphone : type, contenu.</summary>
    readonly Action<byte, ReadOnlyMemory<byte>> _send;
    readonly object _lock = new();
    readonly Timer _watch;
    WasapiLoopbackCapture? _cap;
    MMDevice? _dev;
    string _devId = "";
    bool _weMuted, _disposed;
    volatile float _gain = 1;
    byte[] _out = new byte[0];
    int _outLen, _packet, _ticks;

    public PcAudio(Action<byte, ReadOnlyMemory<byte>> send)
    {
        _send = send;
        lock (_lock) Start();
        _watch = new Timer(_ => Watch(), null, 250, 250);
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

    void Start()
    {
        using var en = new MMDeviceEnumerator();
        _dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        _devId = _dev.ID;
        _cap = new WasapiLoopbackCapture(_dev);
        var f = _cap.WaveFormat;
        _packet = f.SampleRate / 100 * 4;
        _out = new byte[Math.Max(_packet, 4) * 8];
        _outLen = 0;
        var start = new byte[4];
        BitConverter.TryWriteBytes(start, f.SampleRate);
        _send(MsgStart, start);
        _cap.DataAvailable += OnData;
        _cap.StartRecording();
        ReadGain();
        if (!_dev.AudioEndpointVolume.Mute)
        {
            _dev.AudioEndpointVolume.Mute = true;
            _weMuted = true;
            try { Directory.CreateDirectory(Updater.Dir); File.WriteAllText(MutedFile, _devId); } catch { }
        }
    }

    void Halt()
    {
        var cap = _cap;
        _cap = null;
        if (cap != null)
        {
            cap.DataAvailable -= OnData;
            try { cap.StopRecording(); } catch { }
            cap.Dispose();
        }
        if (_weMuted && _dev != null)
        {
            try { _dev.AudioEndpointVolume.Mute = false; } catch { }
            try { File.Delete(MutedFile); } catch { }
        }
        _weMuted = false;
        _dev?.Dispose();
        _dev = null;
    }

    void ReadGain()
    {
        try
        {
            var v = _dev!.AudioEndpointVolume;
            _gain = (float)Math.Pow(10, v.MasterVolumeLevel / 20.0);
        }
        catch { _gain = 1; }
    }

    /// <summary>Volume du PC suivi en continu ; sortie par défaut changée : on suit la nouvelle.</summary>
    void Watch()
    {
        lock (_lock)
        {
            if (_disposed || _dev == null) return;
            ReadGain();
            if (++_ticks % 8 != 0) return; // sortie par défaut vérifiée toutes les 2 s
            try
            {
                using var en = new MMDeviceEnumerator();
                using var now = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (now.ID == _devId && _cap?.CaptureState == CaptureState.Capturing) return;
                Halt();
                Start();
            }
            catch { }
        }
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        var f = ((WasapiLoopbackCapture)sender!).WaveFormat;
        int ch = f.Channels, bytes = f.BitsPerSample / 8, frame = f.BlockAlign;
        bool isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && bytes == 4);
        float gain = _gain;
        var b = e.Buffer;
        for (int p = 0; p + frame <= e.BytesRecorded; p += frame)
        {
            float S(int c)
            {
                int o = p + c * bytes;
                return isFloat ? BitConverter.ToSingle(b, o)
                    : bytes == 2 ? BitConverter.ToInt16(b, o) / 32768f
                    : bytes == 3 ? ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f
                    : BitConverter.ToInt32(b, o) / 2147483648f;
            }
            float l, r;
            if (ch == 1) l = r = S(0);
            else
            {
                l = S(0); r = S(1);
                // Ordre Windows : AvG, AvD, centre, caisson, arrière G/D, côtés G/D. Le caisson est laissé de côté.
                if (ch >= 3) { float c = S(2) * 0.707f; l += c; r += c; }
                if (ch >= 6) { l += S(4) * 0.707f; r += S(5) * 0.707f; }
                if (ch >= 8) { l += S(6) * 0.707f; r += S(7) * 0.707f; }
            }
            Put(l * gain); Put(r * gain);
            if (_outLen >= _packet)
            {
                _send(MsgData, new ReadOnlyMemory<byte>(_out, 0, _outLen).ToArray());
                _outLen = 0;
            }
        }
    }

    void Put(float v)
    {
        int s = (int)(Math.Clamp(v, -1f, 1f) * 32767);
        _out[_outLen++] = (byte)s;
        _out[_outLen++] = (byte)(s >> 8);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _watch.Dispose();
            Halt();
        }
        try { _send(MsgStop, ReadOnlyMemory<byte>.Empty); } catch { }
    }
}
