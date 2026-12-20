using System.Runtime.InteropServices;
using System.Windows;
using TopBar.Interop;

namespace TopBar.Services;

/// <summary>Master volume and mute of the default playback device, with change notifications.</summary>
internal sealed class AudioService : IDisposable
{
    private const uint ClsCtxAll = 0x17;

    private IAudioEndpointVolume? _endpoint;
    private VolumeCallback? _callback;

    public bool Available { get; private set; }

    /// <summary>True when the device pushes volume changes to us; otherwise the bar polls.</summary>
    public bool CallbackRegistered { get; private set; }

    public float Volume { get; private set; }
    public bool Muted { get; private set; }

    public event Action? VolumeChanged;

    public AudioService()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out var device);

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object endpoint);
            _endpoint = (IAudioEndpointVolume)endpoint;

            _callback = new VolumeCallback(OnNativeVolumeChanged);
            try
            {
                _endpoint.RegisterControlChangeNotify(_callback);
                CallbackRegistered = true;
            }
            catch (COMException)
            {
                CallbackRegistered = false;
            }

            Refresh();
            Available = true;
        }
        catch (Exception ex)
        {
            Available = false;
            App.Log(ex);
        }
    }

    public void SetVolume(float volume)
    {
        if (_endpoint is null) return;
        try
        {
            var context = Guid.Empty;
            _endpoint.SetMasterVolumeLevelScalar(Math.Clamp(volume, 0f, 1f), ref context);
        }
        catch (COMException ex)
        {
            App.Log(ex);
        }
    }

    public void SetMuted(bool muted)
    {
        if (_endpoint is null) return;
        try
        {
            var context = Guid.Empty;
            _endpoint.SetMute(muted, ref context);
        }
        catch (COMException ex)
        {
            App.Log(ex);
        }
    }

    private void OnNativeVolumeChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        if (dispatcher.CheckAccess())
        {
            Refresh();
            VolumeChanged?.Invoke();
        }
        else
        {
            dispatcher.BeginInvoke(() =>
            {
                Refresh();
                VolumeChanged?.Invoke();
            });
        }
    }

    private void Refresh()
    {
        if (_endpoint is null) return;
        try
        {
            _endpoint.GetMasterVolumeLevelScalar(out float level);
            _endpoint.GetMute(out bool muted);
            Volume = Math.Clamp(level, 0f, 1f);
            Muted = muted;
        }
        catch (COMException ex)
        {
            // The default device was removed or replaced; the prototype does not re-bind.
            Available = false;
            App.Log(ex);
        }
    }

    public void Dispose()
    {
        if (_endpoint is not null && _callback is not null && CallbackRegistered)
        {
            try { _endpoint.UnregisterControlChangeNotify(_callback); }
            catch (COMException) { }
        }
        CallbackRegistered = false;
        _endpoint = null;
        _callback = null;
    }

    [ComVisible(true)]
    private sealed class VolumeCallback : IAudioEndpointVolumeCallback
    {
        private readonly Action _onNotify;

        public VolumeCallback(Action onNotify) => _onNotify = onNotify;

        public void OnNotify(IntPtr notifyData) => _onNotify();
    }
}
