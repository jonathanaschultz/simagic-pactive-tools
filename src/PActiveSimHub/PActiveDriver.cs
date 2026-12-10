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
    ///  - input 0x01: pedal state, three 12-bit axes at bytes 1-6 (the HPR layout). The brake (bytes 3-4) is confirmed: it
    ///    matches the game's brake input exactly (docs/protocol.md section 9). Clutch/throttle slots are unverified.
    ///  - input 0x02: framed protobuf from the pedal; byte 3 is the session id SimPro Manager assigned.
    ///  - output 0x80: framed RunEffects (msg 2, cat 3), sent with the current session id. A tone plays until a frame with
    ///    frequency 0 stops it. The pedal plays 0.35 x the wire frequency. ("Tone" output.)
    ///  - output 0x03: raw pulse-train report, one 64-byte report for all three pedals, exact Hz, no session needed, stops by
    ///    itself after 10 periods. Felt more strongly than RunEffects, but it also moves the brake value the game reads by
    ///    ~10 % per tick while it plays (measured in iRacing). ("Pulse" output, opt-in.)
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
        readonly bool[] wasActive = new bool[3];    // RunEffects tone playing
        readonly bool[] wasPulse = new bool[3];     // report 0x03 slot playing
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

        /// <summary>Per pedal: true = Pulse output (report 0x03), false = Tone output (RunEffects).</summary>
        volatile bool[] pedalPulse = { false, false, false };

        public void SetPulseOutput(bool clutch, bool brake, bool throttle)
        {
            var cur = pedalPulse;
            if (cur[0] == clutch && cur[1] == brake && cur[2] == throttle)
                return;
            pedalPulse = new[] { clutch, brake, throttle };
            Log($"pulse output (report 0x03): clutch={clutch} brake={brake} throttle={throttle}");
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
            bool sessionOk = SessionValid;   // RunEffects needs SimPro's session; report 0x03 does not
            bool[] enabled = pedalEnabled, pulse = pedalPulse;
            var pulseHz = new int[3];
            var pulseAmp = new int[3];
            bool sendPulse = false;
            for (int i = 0; i < snap.Length; i++)
            {
                if (!enabled[i] && !wasActive[i] && !wasPulse[i])
                    continue;   // no such P-Active pedal (e.g. HPR / P2000 clutch and throttle): send nothing for it
                if (!enabled[i])
                    snap[i] = default;   // pedal just unticked in SimHub: falls through to one stop
                int amp = (int)Math.Round(Math.Max(0, Math.Min(1, snap[i].Gain)) * 100);
                int hz = Math.Max(0, Math.Min(MaxFrequency, snap[i].Frequency));
                bool active = amp > 0 && hz >= MinFrequency;
                bool tone = active && !pulse[i], pul = active && pulse[i];

                if (sessionOk)
                {
                    if (tone)
                    {
                        int freq = (int)Math.Round(hz / FirmwareFrequencyScale);   // wire value; pedal plays 0.35 x this
                        Write(Protocol.RunEffects((byte)session, i + 1, amp, freq, ElapseMs));
                        lastAmp[i] = amp;
                    }
                    else if (wasActive[i])
                    {
                        Write(Protocol.RunEffects((byte)session, i + 1, lastAmp[i], 0, StopElapseMs));
                    }
                    wasActive[i] = tone;
                }

                if (pul)
                {
                    pulseHz[i] = hz;   // exact Hz on this channel
                    pulseAmp[i] = amp;
                }
                if (pul || wasPulse[i])
                    sendPulse = true;  // playing, or one report with this slot at 0 to stop it at once
                wasPulse[i] = pul;
            }
            // One report carries all three slots. It is only sent while one of our pulse slots plays (or to stop one), so an
            // idle plugin never touches report 0x03; while it plays, the other slots are 0 (silent).
            if (sendPulse)
                Write(Protocol.Report03(pulseHz, pulseAmp));
        }

        void SendStops(bool force)
        {
            bool anyPulse = false;
            for (int i = 0; i < 3; i++)
            {
                anyPulse |= wasPulse[i];
                wasPulse[i] = false;
            }
            if (anyPulse)
                Write(Protocol.Report03(new int[3], new int[3]));   // all slots 0 = stop all at once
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

        /// <summary>
        /// Report 0x03 (docs/protocol.md section 7): [0]=0x03, [1..3]=Hz for clutch/brake/throttle (0 = off), then per pedal
        /// 10 int16 little-endian samples of -200 x amplitude % at bytes 4/24/44. Exact Hz; self-stops after 10 periods.
        /// </summary>
        public static byte[] Report03(int[] hz, int[] amplitude)
        {
            var r = new byte[64];
            r[0] = 0x03;
            for (int p = 0; p < 3; p++)
            {
                int f = Math.Max(0, Math.Min(255, hz[p]));
                int a = Math.Max(0, Math.Min(100, amplitude[p]));
                if (f == 0 || a == 0)
                    continue;
                r[1 + p] = (byte)f;
                short sample = (short)(-200 * a);
                for (int k = 0; k < 10; k++)
                {
                    r[4 + 20 * p + 2 * k] = (byte)(sample & 0xFF);
                    r[5 + 20 * p + 2 * k] = (byte)((sample >> 8) & 0xFF);
                }
            }
            return r;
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
