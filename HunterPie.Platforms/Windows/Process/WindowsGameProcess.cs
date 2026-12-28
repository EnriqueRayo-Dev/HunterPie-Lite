using HunterPie.Core.Domain.Enums;
using HunterPie.Core.Domain.Memory;
using HunterPie.Core.Domain.Process.Entity;
using HunterPie.Core.Extensions;
using HunterPie.Platforms.Windows.Api.Kernel;
using HunterPie.Platforms.Windows.Api.User;
using SystemProcess = System.Diagnostics.Process;

namespace HunterPie.Platforms.Windows.Process;

internal class WindowsGameProcess : IGameProcess, IDisposable
{
    private bool? _lastFocused;
    private bool _disposed;

    public required SystemProcess SystemProcess { get; init; }
    public required IntPtr Handle { get; init; }
    public required string Name { get; init; }
    public required GameProcessType Type { get; init; }
    public required IMemoryAsync Memory { get; init; }

    public event EventHandler<EventArgs>? Focus;
    public event EventHandler<EventArgs>? Blur;

    public Task UpdateAsync()
    {
        IntPtr foregroundWindowHandle = User32.GetForegroundWindow();
        bool isFocused = foregroundWindowHandle == SystemProcess.MainWindowHandle;

        if (_lastFocused == isFocused)
            return Task.CompletedTask;

        _lastFocused = isFocused;

        EventHandler<EventArgs>? eventToDispatch = isFocused switch
        {
            true => Focus,
            _ => Blur
        };

        this.Dispatch(
            toDispatch: eventToDispatch,
            data: EventArgs.Empty
        );

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (Handle != IntPtr.Zero)
            Kernel32.CloseHandle(Handle);

        SystemProcess.Dispose();
    }
}