using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GamepadlyLink
{
    internal sealed class EndpointInfo
    {
        public string Id;
        public string Name;
        public int Channels;
        public int SampleRate;
        public int VolumePercent;
        public bool Muted;
        public bool IsDefault;
        public bool IsDualSense;
    }

    internal static class WasapiHelper
    {
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly PROPERTYKEY PKEY_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 14
        };

        public static List<EndpointInfo> EnumerateDevices()
        {
            var list = new List<EndpointInfo>();
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection col = null;
            IMMDevice defDev = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                string defId = "";
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, 0, out defDev) == 0 && defDev != null)
                        defDev.GetId(out defId);
                }
                catch { }
                finally
                {
                    NativeWin32.SafeReleaseCom(defDev);
                    defDev = null;
                }

                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out col));
                uint count;
                col.GetCount(out count);

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    IPropertyStore store = null;
                    object volObj = null;
                    object cliObj = null;
                    IntPtr pFmt = IntPtr.Zero;
                    PROPVARIANT pv = default(PROPVARIANT);
                    bool hasPv = false;

                    try
                    {
                        col.Item(i, out dev);
                        string id;
                        dev.GetId(out id);

                        dev.OpenPropertyStore(0, out store);
                        PROPERTYKEY key = PKEY_FriendlyName;
                        if (store.GetValue(ref key, out pv) == 0) hasPv = true;
                        string name = (hasPv && pv.vt == 31 && pv.p1 != IntPtr.Zero)
                            ? Marshal.PtrToStringUni(pv.p1)
                            : "(unknown)";

                        int volPct = 100;
                        bool muted = false;
                        try
                        {
                            Guid gVol = IID_IAudioEndpointVolume;
                            dev.Activate(ref gVol, 23, IntPtr.Zero, out volObj);
                            var vol = (IAudioEndpointVolume)volObj;
                            float scalar;
                            vol.GetMasterVolumeLevelScalar(out scalar);
                            vol.GetMute(out muted);
                            volPct = (int)Math.Round(scalar * 100.0);
                        }
                        catch { }

                        int ch = 2;
                        int sr = 48000;
                        try
                        {
                            Guid gCli = IID_IAudioClient;
                            dev.Activate(ref gCli, 23, IntPtr.Zero, out cliObj);
                            var cli = (IAudioClient)cliObj;
                            cli.GetMixFormat(out pFmt);
                            if (pFmt != IntPtr.Zero)
                            {
                                var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(pFmt, typeof(WAVEFORMATEX));
                                ch = fmt.nChannels;
                                sr = (int)fmt.nSamplesPerSec;
                            }
                        }
                        catch { }

                        string lower = (name ?? "").ToLowerInvariant();
                        bool isDs = lower.Contains("dualsense") || lower.Contains("wireless controller") || lower.Contains("dsx");

                        list.Add(new EndpointInfo
                        {
                            Id = id,
                            Name = name,
                            Channels = ch,
                            SampleRate = sr,
                            VolumePercent = volPct,
                            Muted = muted,
                            IsDefault = string.Equals(id, defId, StringComparison.OrdinalIgnoreCase),
                            IsDualSense = isDs
                        });
                    }
                    catch { }
                    finally
                    {
                        if (pFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pFmt);
                        if (hasPv) { try { NativeWin32.PropVariantClear(ref pv); } catch { } }
                        NativeWin32.SafeReleaseCom(cliObj);
                        NativeWin32.SafeReleaseCom(volObj);
                        NativeWin32.SafeReleaseCom(store);
                        NativeWin32.SafeReleaseCom(dev);
                    }
                }
            }
            finally
            {
                NativeWin32.SafeReleaseCom(col);
                NativeWin32.SafeReleaseCom(enumerator);
            }

            return list;
        }

        public static string EndpointsToJson(List<EndpointInfo> list)
        {
            var sb = new StringBuilder();
            sb.Append("{\"available\":true,\"devices\":[");
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (i > 0) sb.Append(",");
                sb.Append("{");
                sb.AppendFormat("\"id\":\"{0}\",", JsonUtil.Escape(e.Id));
                sb.AppendFormat("\"name\":\"{0}\",", JsonUtil.Escape(e.Name));
                sb.AppendFormat("\"channels\":{0},", e.Channels);
                sb.AppendFormat("\"sampleRate\":{0},", e.SampleRate);
                sb.AppendFormat("\"volumePercent\":{0},", e.VolumePercent);
                sb.AppendFormat("\"muted\":{0},", e.Muted ? "true" : "false");
                sb.AppendFormat("\"isDefault\":{0},", e.IsDefault ? "true" : "false");
                sb.AppendFormat("\"isDualSense\":{0}", e.IsDualSense ? "true" : "false");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static EndpointInfo SelectEndpoint(string requestedIdOrName)
        {
            var list = EnumerateDevices();
            if (!string.IsNullOrEmpty(requestedIdOrName))
            {
                foreach (var e in list)
                    if (string.Equals(e.Id, requestedIdOrName, StringComparison.OrdinalIgnoreCase)) return e;
                foreach (var e in list)
                    if ((e.Name ?? "").IndexOf(requestedIdOrName, StringComparison.OrdinalIgnoreCase) >= 0) return e;
            }
            foreach (var e in list) if (e.IsDualSense && e.Channels >= 4) return e;
            foreach (var e in list) if (e.IsDualSense) return e;
            return null;
        }
    }

    /// <summary>
    /// Event-driven WASAPI shared-mode renderer (AUDCLNT_STREAMFLAGS_EVENTCALLBACK)
    /// with deterministic COM/Win32 handle teardown and safe fallback for drivers without event callbacks.
    /// </summary>
    internal sealed class ActiveWasapiStream : IDisposable
    {
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        private readonly FloatRingBuffer _ring;
        private readonly int _maxBacklogFloats;
        private readonly Func<bool> _syncSystemVolumeGetter;
        private volatile bool _running;
        private IntPtr _wakeEvent = IntPtr.Zero;
        private readonly Thread _renderThread;

        public EndpointInfo Target { get; private set; }
        public int Channels { get; private set; }
        public int SampleRate { get; private set; }
        public uint BufferFrames { get; private set; }
        public bool EventDriven { get; private set; }
        public bool SyncSystemVolumeEnabled { get { return _syncSystemVolumeGetter == null || _syncSystemVolumeGetter(); } }

        private static float ComputeSpeakerGainFromSystemVolume(float scalar, bool muted)
        {
            if (muted || scalar <= 0.001f) return 0f;
            if (scalar >= 0.999f) return 1f;
            // Matches Windows Core Audio perceptual volume taper (~-11 dB @ 50%, ~-26 dB @ 20%, ~-37 dB @ 10%)
            // while remaining strictly bounded in [0, 1] across all DAC/headset hardware dB ranges.
            double curved = Math.Pow((double)scalar, 1.85);
            if (double.IsNaN(curved) || curved <= 0.0) return 0f;
            if (curved >= 1.0) return 1f;
            return (float)curved;
        }

        public ActiveWasapiStream(EndpointInfo target, Func<bool> syncSystemVolumeGetter = null)
        {
            Target = target;
            _syncSystemVolumeGetter = syncSystemVolumeGetter;
            _ring = new FloatRingBuffer(48000); // 250ms @ 48kHz 4ch
            _maxBacklogFloats = (48000 * 70 / 1000) * 4; // 70ms cap

            using (var readyEvent = new ManualResetEventSlim(false))
            {
                Exception initErr = null;
                _running = true;

                _renderThread = new Thread(() =>
                {
                    IMMDeviceEnumerator enumerator = null;
                    IMMDevice dev = null;
                    object cliObj = null;
                    object renderObj = null;
                    IAudioClient audioClient = null;
                    IAudioRenderClient renderClient = null;
                    IntPtr pMixFmt = IntPtr.Zero;
                    IntPtr hEvent = IntPtr.Zero;

                    // Cached Windows default-endpoint volume tracker (STA-owned, scales Ch0/Ch1 only)
                    string cachedDefId = "";
                    IAudioEndpointVolume cachedDefVol = null;
                    bool defaultIsSameAsTarget = false;
                    float targetSpeakerGain = 1f;
                    float currentSpeakerGain = 1f;
                    int lastEndpointCheckTick = 0;
                    int lastVolCheckTick = 0;

                    Action releaseDefaultVol = () =>
                    {
                        NativeWin32.SafeReleaseCom(cachedDefVol);
                        cachedDefVol = null;
                        cachedDefId = "";
                        defaultIsSameAsTarget = false;
                    };

                    Action<bool> refreshSystemSpeakerGain = (forceEndpointCheck) =>
                    {
                        if (!SyncSystemVolumeEnabled)
                        {
                            targetSpeakerGain = 1f;
                            return;
                        }

                        int nowTick = Environment.TickCount;
                        bool needEndpointCheck = forceEndpointCheck ||
                            (!defaultIsSameAsTarget && cachedDefVol == null) ||
                            unchecked((uint)(nowTick - lastEndpointCheckTick)) >= 800u;

                        if (needEndpointCheck && enumerator != null)
                        {
                            lastEndpointCheckTick = nowTick;
                            IMMDevice defDev = null;
                            try
                            {
                                if (enumerator.GetDefaultAudioEndpoint(0, 0, out defDev) == 0 && defDev != null)
                                {
                                    string defId;
                                    if (defDev.GetId(out defId) == 0 && !string.IsNullOrEmpty(defId))
                                    {
                                        if (!string.Equals(defId, cachedDefId, StringComparison.OrdinalIgnoreCase))
                                        {
                                            releaseDefaultVol();
                                            cachedDefId = defId;
                                            // Avoid double-attenuation if the user set DualSense itself as Windows default
                                            if (string.Equals(defId, target.Id, StringComparison.OrdinalIgnoreCase))
                                            {
                                                defaultIsSameAsTarget = true;
                                                targetSpeakerGain = 1f;
                                            }
                                            else
                                            {
                                                object volObj = null;
                                                Guid gVol = IID_IAudioEndpointVolume;
                                                if (defDev.Activate(ref gVol, 23, IntPtr.Zero, out volObj) == 0 && volObj != null)
                                                {
                                                    cachedDefVol = (IAudioEndpointVolume)volObj;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                            finally
                            {
                                NativeWin32.SafeReleaseCom(defDev);
                            }
                        }

                        if (defaultIsSameAsTarget)
                        {
                            targetSpeakerGain = 1f;
                            return;
                        }

                        bool needVolCheck = forceEndpointCheck || unchecked((uint)(nowTick - lastVolCheckTick)) >= 80u;
                        if (needVolCheck && cachedDefVol != null)
                        {
                            lastVolCheckTick = nowTick;
                            try
                            {
                                float scalar;
                                bool muted;
                                if (cachedDefVol.GetMasterVolumeLevelScalar(out scalar) == 0 &&
                                    cachedDefVol.GetMute(out muted) == 0)
                                {
                                    targetSpeakerGain = ComputeSpeakerGainFromSystemVolume(scalar, muted);
                                }
                                else
                                {
                                    releaseDefaultVol();
                                }
                            }
                            catch
                            {
                                releaseDefaultVol();
                            }
                        }
                    };

                    try
                    {
                        enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                        Marshal.ThrowExceptionForHR(enumerator.GetDevice(target.Id, out dev));

                        Guid gCli = IID_IAudioClient;
                        Marshal.ThrowExceptionForHR(dev.Activate(ref gCli, 23, IntPtr.Zero, out cliObj));
                        audioClient = (IAudioClient)cliObj;

                        Marshal.ThrowExceptionForHR(audioClient.GetMixFormat(out pMixFmt));
                        var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(pMixFmt, typeof(WAVEFORMATEX));

                        bool useEventCallback = false;
                        hEvent = NativeWin32.CreateEvent(IntPtr.Zero, false, false, null);
                        if (hEvent != IntPtr.Zero)
                        {
                            int hrEvt = audioClient.Initialize(
                                NativeWin32.AUDCLNT_SHAREMODE_SHARED,
                                NativeWin32.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                                0, // Let WASAPI select optimal default shared period
                                0,
                                pMixFmt,
                                IntPtr.Zero
                            );
                            if (hrEvt == 0 && audioClient.SetEventHandle(hEvent) == 0)
                            {
                                useEventCallback = true;
                                _wakeEvent = hEvent;
                            }
                            else
                            {
                                NativeWin32.CloseHandle(hEvent);
                                hEvent = IntPtr.Zero;
                                // Re-activate cleanly for timer-backed fallback if driver rejected event callback
                                NativeWin32.SafeReleaseCom(audioClient);
                                audioClient = null;
                                cliObj = null;
                                Marshal.ThrowExceptionForHR(dev.Activate(ref gCli, 23, IntPtr.Zero, out cliObj));
                                audioClient = (IAudioClient)cliObj;
                                Marshal.ThrowExceptionForHR(audioClient.Initialize(
                                    NativeWin32.AUDCLNT_SHAREMODE_SHARED,
                                    0,
                                    300000, // 30ms buffer fallback
                                    0,
                                    pMixFmt,
                                    IntPtr.Zero
                                ));
                            }
                        }
                        else
                        {
                            Marshal.ThrowExceptionForHR(audioClient.Initialize(
                                NativeWin32.AUDCLNT_SHAREMODE_SHARED,
                                0,
                                300000,
                                0,
                                pMixFmt,
                                IntPtr.Zero
                            ));
                        }

                        Marshal.FreeCoTaskMem(pMixFmt);
                        pMixFmt = IntPtr.Zero;

                        uint bufFrames;
                        Marshal.ThrowExceptionForHR(audioClient.GetBufferSize(out bufFrames));

                        Guid gRender = IID_IAudioRenderClient;
                        Marshal.ThrowExceptionForHR(audioClient.GetService(ref gRender, out renderObj));
                        renderClient = (IAudioRenderClient)renderObj;

                        // Pre-fill initial buffer with silence
                        IntPtr pInit;
                        Marshal.ThrowExceptionForHR(renderClient.GetBuffer(bufFrames, out pInit));
                        byte[] zeros = new byte[bufFrames * fmt.nBlockAlign];
                        Marshal.Copy(zeros, 0, pInit, zeros.Length);
                        Marshal.ThrowExceptionForHR(renderClient.ReleaseBuffer(bufFrames, 0));

                        Marshal.ThrowExceptionForHR(audioClient.Start());

                        Channels = fmt.nChannels;
                        SampleRate = (int)fmt.nSamplesPerSec;
                        BufferFrames = bufFrames;
                        EventDriven = useEventCallback;

                        // Seed initial speaker gain before first audio frame so playback starts at exact Windows volume
                        refreshSystemSpeakerGain(true);
                        currentSpeakerGain = targetSpeakerGain;

                        readyEvent.Set();

                        int outCh = fmt.nChannels;
                        float[] renderBuf = new float[bufFrames * outCh];

                        while (_running)
                        {
                            if (useEventCallback)
                            {
                                NativeWin32.WaitForSingleObject(hEvent, 100);
                                if (!_running) break;
                            }

                            refreshSystemSpeakerGain(false);

                            uint padding;
                            int hrPad = audioClient.GetCurrentPadding(out padding);
                            if (hrPad != 0) break; // Device unplugged / invalidated

                            uint avail = bufFrames > padding ? bufFrames - padding : 0;
                            if (avail > 0)
                            {
                                IntPtr pData;
                                if (renderClient.GetBuffer(avail, out pData) == 0)
                                {
                                    _ring.ReadFrames(renderBuf, (int)avail, outCh, ref currentSpeakerGain, targetSpeakerGain);
                                    Marshal.Copy(renderBuf, 0, pData, (int)(avail * outCh));
                                    renderClient.ReleaseBuffer(avail, 0);
                                }
                            }

                            if (!useEventCallback)
                            {
                                Thread.Sleep(4);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        initErr = ex;
                        try { readyEvent.Set(); } catch { }
                    }
                    finally
                    {
                        releaseDefaultVol();
                        if (pMixFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixFmt);
                        try { if (audioClient != null) audioClient.Stop(); } catch { }
                        _wakeEvent = IntPtr.Zero;
                        if (hEvent != IntPtr.Zero) NativeWin32.CloseHandle(hEvent);
                        NativeWin32.SafeReleaseCom(renderClient);
                        NativeWin32.SafeReleaseCom(audioClient);
                        NativeWin32.SafeReleaseCom(dev);
                        NativeWin32.SafeReleaseCom(enumerator);
                    }
                });

                _renderThread.SetApartmentState(ApartmentState.STA);
                _renderThread.Priority = ThreadPriority.AboveNormal;
                _renderThread.IsBackground = true;
                _renderThread.Start();

                readyEvent.Wait(4000);
                if (initErr != null) throw initErr;
            }
        }

        public void PushInterleavedBytes(byte[] bytes, int offset, int count)
        {
            int aligned = (count / 16) * 16;
            if (aligned <= 0) return;
            float[] floats = new float[aligned / 4];
            Buffer.BlockCopy(bytes, offset, floats, 0, aligned);
            _ring.Write(floats, floats.Length, _maxBacklogFloats);
        }

        public void Dispose()
        {
            _running = false;
            IntPtr h = _wakeEvent;
            if (h != IntPtr.Zero)
            {
                try { NativeWin32.SetEvent(h); } catch { }
            }
            try
            {
                if (_renderThread != null && _renderThread.IsAlive)
                    _renderThread.Join(500);
            }
            catch { }
        }
    }
}
