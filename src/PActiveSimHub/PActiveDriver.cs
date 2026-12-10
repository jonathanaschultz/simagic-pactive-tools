using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BA63Driver;
using BA63Driver.Base;
using BA63Driver.Interfaces;
using HidSharp;

namespace PActiveSimHub
{
    /// <summary>
    /// HID driver for the Simagic P-Active (3670:0904, interface MI_03). Protocol: docs/protocol.md.
    ///  - input 0x01: pedal state. Parsed here as three 12-bit axes at bytes 1-6 (the HPR layout); this is NOT fully confirmed
    ///    for the P-Active (see docs), so SimHub's native "block effects when not pressed" should not rely on it. but, it seems good enough for now :)
    ///  - input 0x02: framed protobuf from the pedal; byte 3 is the session id SimPro Manager assigned.
    ///  - output 0x80: framed RunEffects (msg 2, cat 3), sent with the current session id. A tone plays until a frame with
    ///    frequency 0 stops it.
    /// SimHub calls Display() when values change (plus every 5 s). A sender thread sends at once when a value changes and
    /// re-sends the latest state every SendIntervalMs, so a lost frame is repaired quickly.
    /// </summary>
    public sealed class PActiveDriver : DriverBase, IUSBDriver, IAxisStatesDevice
    {
        public const int Vid = 0x3670, Pid = 0x0904; // as new hardware revisions arrive, this is likely to change
        // "elapse_time_ms" is really the firmware's frequency slew rate in Hz/s (docs/protocol.md): every effect starts at 0 Hz
        // and climbs at this rate. SimPro Manager uses 400 (a 50 Hz cue needs 125 ms to reach pitch); 4000 gets there in ~13 ms.
        const int SendIntervalMs = 25, MinGapMs = 2, ElapseMs = 4000, StopElapseMs = 1000;
        // MinFrequency/MaxFrequency are in Hz as felt (SimHub's values). The firmware multiplies the wire frequency by 0.35
        // (measured: wire 30 -> 10.4 Hz, 90 -> 31.5 Hz), so the wire value is Hz / 0.35.
        const int MinFrequency = 1, MaxFrequency = 250;
        const double FirmwareFrequencyScale = 0.35;

        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly HidStream stream;
        readonly int outLen;
        readonly object gate = new object();
        readonly MotorState[] target = new MotorState[3];
        readonly bool[] wasActive = new bool[3];
        readonly int[] lastAmp = new int[3];
        readonly Thread reader, sender;
        volatile bool exit;
        volatile int session = -1;
        DateTime lastSessionSeen = DateTime.MinValue;

        public double[] AxisStates { get; } = new double[3];
        public int Session => session;
        public long FramesSent;

        PActiveDriver(HidDevice device, HidStream stream)
        {
            this.stream = stream;
            outLen = device.GetMaxOutputReportLength();
            SerialNumber = SafeSerial(device);
            stream.ReadTimeout = 500;
            stream.WriteTimeout = 200;
            IsConnected = true;
            reader = new Thread(ReadLoop) { IsBackground = true, Name = "P-Active HID read" };
            sender = new Thread(SendLoop) { IsBackground = true, Name = "P-Active HID send" };
            reader.Start();
            sender.Start();
            Log($"opened {device.DevicePath} (out report {outLen} B)");
        }

        public static PActiveDriver Open()
        {
            foreach (HidDevice d in DeviceList.Local.GetHidDevices(Vid, Pid))
            {
                try
                {
                    // Only the haptics/config interface has output reports of 64 bytes (report id + 63).
                    if (d.GetMaxOutputReportLength() < 64)
                        continue;
                    if (d.TryOpen(out HidStream s))
                        return new PActiveDriver(d, s);
                }
                catch (Exception e)
                {
                    Log("open failed: " + e.Message);
                }
            }
            return null;
        }

        static string SafeSerial(HidDevice d)
        {
            try { return d.GetSerialNumber(); } catch { return null; }
        }

        internal static void Log(string msg)
        {
            try { SimHub.Logging.Current.Info("[P-Active] " + msg); } catch { }
        }

        /// <summary>Latest per-pedal state from SimHub: index 0 clutch, 1 brake, 2 throttle.</summary>
        public void SetStates(MotorStates states)
        {
            bool changed = false;
            lock (gate)
            {
                for (int i = 0; i < target.Length; i++)
                {
                    var s = states.States[i];
                    var o = target[i];
                    if (o.Gain != s.Gain || o.Frequency != s.Frequency)
                        changed = true;
                    target[i] = s;
                }
            }
            if (changed)
                wake.Set();   // send now instead of waiting for the next keep-alive tick
        }

        /// <summary>Which pedals are P-Active pedals (index 0 clutch, 1 brake, 2 throttle), from each pedal's "Enabled" checkbox.</summary>
        volatile bool[] pedalEnabled = { false, true, false };

        public void SetEnabledPedals(bool clutch, bool brake, bool throttle)
        {
            var cur = pedalEnabled;
            if (cur[0] == clutch && cur[1] == brake && cur[2] == throttle)
                return;
            pedalEnabled = new[] { clutch, brake, throttle };
            Log($"pedals enabled: clutch={clutch} brake={brake} throttle={throttle}");
            wake.Set();
        }

        public void Clear()
        {
            lock (gate)
            {
                for (int i = 0; i < target.Length; i++)
                    target[i] = default;
            }
            SendStops(force: true);
        }

        public void Dispose()
        {
            if (exit)
                return;
            try { Clear(); } catch { }
            exit = true;
            IsConnected = false;
            try { sender.Join(500); } catch { }
            try { stream.Dispose(); } catch { }
            try { reader.Join(1000); } catch { }
            Log($"closed after {FramesSent} frames");
        }

        void ReadLoop()
        {
            var buf = new byte[256];
            while (!exit)
            {
                int n;
                try
                {
                    n = stream.Read(buf, 0, buf.Length);
                }
                catch (TimeoutException) { continue; }
                catch (IOException e) when (e.InnerException is TimeoutException || e.Message.Contains("timed out")) { continue; }
                catch (Exception e)
                {
                    if (!exit)
                    {
                        Log("read failed, marking disconnected: " + e.Message);
                        IsConnected = false;
                    }
                    return;
                }
                if (n < 7)
                    continue;
                if (buf[0] == 0x01) // actual axis values for each pedal
                {
                    for (int i = 0; i < 3; i++)
                        AxisStates[i] = (buf[2 * i + 1] | (buf[2 * i + 2] << 8)) / 4095.0;
                }
                else if (buf[0] == 0x02 && n >= 10 && buf[1] == 0x1E && buf[2] == 0x89) // the magic session-ID reporting packet
                {
                    int s = buf[3];
                    if (s != 0xFF)
                    {
                        if (s != session)
                            Log($"session {session} -> {s}");
                        session = s;
                        lastSessionSeen = DateTime.UtcNow;
                    }
                }
            }
        }

        void SendLoop()
        {
            while (!exit)
            {
                try
                {
                    Tick();
                }
                catch (Exception e)
                {
                    if (!exit)
                    {
                        Log("write failed, marking disconnected: " + e.Message);
                        IsConnected = false;
                    }
                    return;
                }
                // Wake at once when SimHub hands over new values (SetStates), else resend every SendIntervalMs.
                // The MinGapMs floor keeps a burst of changes from flooding the bus (SimPro Manager sends every ~6 ms in game, based on my own packet captures).
                wake.WaitOne(SendIntervalMs);
                Thread.Sleep(MinGapMs);
            }
        }

        bool SessionValid => session >= 0 && (DateTime.UtcNow - lastSessionSeen).TotalSeconds < 5;

        void Tick()
        {
            MotorState[] snap; // MotorState inherits from the regular HPR implementation
            lock (gate)
                snap = (MotorState[])target.Clone();
            if (!SessionValid)
                return;
            for (int i = 0; i < snap.Length; i++)
            {
                if (!pedalEnabled[i] && !wasActive[i])
                    continue;   // no such P-Active pedal (e.g. HPR / P2000 clutch and throttle): send nothing for it
                if (!pedalEnabled[i])
                    snap[i] = default;   // pedal just unticked in SimHub: falls through to one stop frame
                int amp = (int)Math.Round(Math.Max(0, Math.Min(1, snap[i].Gain)) * 100);
                int hz = Math.Max(0, Math.Min(MaxFrequency, snap[i].Frequency));
                int freq = (int)Math.Round(hz / FirmwareFrequencyScale);   // wire value; pedal plays 0.35 x this - see docs for reasoning
                bool active = amp > 0 && hz >= MinFrequency;
                if (active)
                {
                    Write(Protocol.RunEffects((byte)session, i + 1, amp, freq, ElapseMs));
                    lastAmp[i] = amp;
                }
                else if (wasActive[i])
                {
                    Write(Protocol.RunEffects((byte)session, i + 1, lastAmp[i], 0, StopElapseMs));
                }
                wasActive[i] = active;
            }
        }

        void SendStops(bool force)
        {
            if (!SessionValid)
                return;
            for (int i = 0; i < 3; i++)
            {
                if (force || wasActive[i])
                {
                    if (wasActive[i])
                        Write(Protocol.RunEffects((byte)session, i + 1, lastAmp[i], 0, StopElapseMs));
                    wasActive[i] = false;
                }
            }
        }

        void Write(byte[] frame)
        {
            var report = new byte[outLen];
            Buffer.BlockCopy(frame, 0, report, 0, Math.Min(frame.Length, outLen));
            stream.Write(report);
            Interlocked.Increment(ref FramesSent);
        }
    }

    /// <summary>SimPro's frame format and the RunEffects protobuf</summary>
    public static class Protocol
    {
        public static byte[] RunEffects(byte session, int partId, int amplitude, int frequency, int elapseMs, int wave = 0)
        {
            var hp = new List<byte>();
            Field(hp, 1, partId);       // part_id: 1 clutch, 2 brake, 3 throttle
            Field(hp, 2, amplitude);    // amplitude %
            Field(hp, 3, frequency);    // Hz; 0 stops the effect
            Field(hp, 4, elapseMs);     // elapse_time_ms
            Field(hp, 5, wave);         // wave_type: 0 sine, 1 triangle, 2 square
            Field(hp, 6, session);      // session_id
            var p = new List<byte>();
            Field(p, 1, 1);             // ctrl = 1
            Varint(p, (3 << 3) | 2);    // haptics (repeated message)
            Varint(p, (ulong)hp.Count);
            p.AddRange(hp);
            return Frame(session, 0x02, 0x03, p);
        }

        public static byte[] Frame(byte session, byte msg, byte cat, List<byte> payload)
        {
            if (payload.Count > 54)
                throw new ArgumentException("payload needs fragmenting");
            var f = new byte[64];
            f[0] = 0x80; f[1] = 0x1E; f[2] = 0x89; f[3] = session; f[4] = msg; f[5] = cat;
            f[6] = (byte)(payload.Count >> 8); f[7] = (byte)payload.Count; f[8] = 1; f[9] = 1;
            payload.CopyTo(f, 10);
            return f;
        }

        static void Field(List<byte> o, int num, long val)
        {
            if (val == 0)
                return;
            Varint(o, (ulong)(num << 3));
            Varint(o, unchecked((ulong)val));
        }

        static void Varint(List<byte> o, ulong v)
        {
            do
            {
                byte b = (byte)(v & 0x7F);
                v >>= 7;
                o.Add(v != 0 ? (byte)(b | 0x80) : b);
            } while (v != 0);
        }
    }
}
