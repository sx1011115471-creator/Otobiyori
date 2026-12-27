// BY @YUZUCREATION
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Otobiyori;

internal sealed class SingleInstanceActivation : IDisposable
{
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _listener;

    private SingleInstanceActivation(Mutex mutex, string channel, Action activate)
    {
        _mutex = mutex;
        _listener = ListenAsync(channel, activate, _closing.Token);
    }

    internal static SingleInstanceActivation? Start(Action activate)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var channel = $"Otobiyori.MusicPlayer.{process.SessionId}.{user.User!.Value}";
        var mutex = new Mutex(false, $@"Local\{channel}");
        if (Acquire(mutex) || (!Signal(channel) && Acquire(mutex)))
            return new SingleInstanceActivation(mutex, channel, activate);

        mutex.Dispose();
        return null;
    }

    private static bool Acquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static bool Signal(string channel)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", channel, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId)) AllowSetForegroundWindow(processId);
            pipe.WriteByte(1);
            return true;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task ListenAsync(string channel, Action activate, CancellationToken token)
    {
        var command = new byte[1];
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(channel, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                request.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    if (await pipe.ReadAsync(command, request.Token).ConfigureAwait(false) == 1 && command[0] == 1)
                        activate();
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        _closing.Cancel();
        try { _listener.GetAwaiter().GetResult(); }
        finally
        {
            _closing.Dispose();
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
