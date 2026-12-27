// BY @YUZUCREATION
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Otobiyori;

internal static class DesktopPlayback
{
    internal static void SetStartup(bool enabled)
    {
        using var startup = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? throw new IOException("The executable path is unavailable.");
            startup.SetValue("Otobiyori", $"\"{executable}\"", RegistryValueKind.String);
        }
        else startup.DeleteValue("Otobiyori", throwOnMissingValue: false);
    }

    internal static void PreventSleep(bool active) => SetThreadExecutionState(active ? 0x80000001u : 0x80000000u);

    internal static IReadOnlyList<AudioOutputDevice> AvailableOutputs()
    {
        var outputs = new List<AudioOutputDevice> { new("", "系统默认设备") };
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device) outputs.Add(new AudioOutputDevice(device.ID, device.FriendlyName));
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        return outputs;
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);
}

internal sealed record AudioOutputDevice(string Id, string Name);

internal sealed class SystemAudioVolume : IDisposable
{
    private MMDeviceEnumerator? _devices;
    private MMDevice? _endpoint;

    internal (double Volume, bool Muted)? Read(string deviceId = "")
    {
        try
        {
            _devices ??= new MMDeviceEnumerator();
            using var current = CurrentDevice(deviceId);
            if (_endpoint?.ID != current.ID)
            {
                _endpoint?.Dispose();
                _endpoint = _devices.GetDevice(current.ID);
            }

            var volume = _endpoint.AudioEndpointVolume;
            return (volume.MasterVolumeLevelScalar * 100, volume.Mute);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            Dispose();
            return null;
        }
    }

    private MMDevice CurrentDevice(string deviceId)
    {
        if (deviceId.Length > 0)
        {
            try
            {
                var device = _devices!.GetDevice(deviceId);
                if (device.State == DeviceState.Active) return device;
                device.Dispose();
            }
            catch (COMException) { }
        }
        return _devices!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    internal void SetVolume(double value)
    {
        if (_endpoint is null) return;
        try { _endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = (float)Math.Clamp(value / 100, 0, 1); }
        catch (COMException) { Dispose(); }
    }

    internal void SetMute(bool muted)
    {
        if (_endpoint is null) return;
        try { _endpoint.AudioEndpointVolume.Mute = muted; }
        catch (COMException) { Dispose(); }
    }

    public void Dispose()
    {
        _endpoint?.Dispose();
        _endpoint = null;
        _devices?.Dispose();
        _devices = null;
    }
}

internal sealed record PlaybackBookmark(string Title, string Artist, string Path, string? ExternalId,
    TimeSpan Duration, double Seconds, string? CoverUrl)
{
    private static string BookmarkFile => System.IO.Path.Combine(ImportedMusicLibrary.DefaultFolder, "playback.json");

    internal static PlaybackBookmark? Read()
    {
        try
        {
            if (File.Exists(BookmarkFile))
                return JsonSerializer.Deserialize<PlaybackBookmark>(File.ReadAllText(BookmarkFile));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or SecurityException) { }
        return null;
    }

    internal void Save()
    {
        var temporary = BookmarkFile + $".{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(ImportedMusicLibrary.DefaultFolder);
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, BookmarkFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
