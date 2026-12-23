using Avalonia.Input;
using SImulator.Implementation.ButtonManagers.WebNew;
using SImulator.ViewModel.ButtonManagers;
using SImulator.ViewModel.Contracts;
using SImulator.ViewModel.Core;
using SImulator.ViewModel.Model;

namespace SImulator.Implementation;

/// <summary>
/// Delivers keys pressed in SImulator windows to the keyboard button manager.
/// </summary>
/// <remarks>
/// macOS does not allow global keyboard hooks without accessibility permissions,
/// so player keys work while a SImulator window (the board or the control window) is active.
/// </remarks>
internal static class KeyboardHub
{
    internal static event Func<Key, bool>? KeyPressed;
    private static readonly HashSet<Key> PressedKeys = new();
    internal static bool RequireFreshPress { get; set; }

    /// <summary>
    /// Processes a key pressed in a SImulator window.
    /// </summary>
    /// <returns>True if the key has been handled.</returns>
    internal static bool OnKeyPressed(Key key) => KeyPressed?.Invoke(key) ?? false;

    internal static bool OnKeyDown(Key key) =>
        (!RequireFreshPress || PressedKeys.Add(key)) && OnKeyPressed(key);

    internal static void OnKeyUp(Key key) => PressedKeys.Remove(key);

    internal static void ClearPressedKeys() => PressedKeys.Clear();
}

/// <summary>
/// Provides keyboard-based player buttons.
/// </summary>
internal sealed class KeyboardButtonManager(IButtonManagerListener buttonManagerListener, bool requireFreshPress)
    : ButtonManagerBase(buttonManagerListener)
{
    public override bool Start()
    {
        KeyboardHub.KeyPressed -= OnKeyPressed;
        KeyboardHub.KeyPressed += OnKeyPressed;
        KeyboardHub.RequireFreshPress = requireFreshPress;
        return true;
    }

    public override void Stop()
    {
        KeyboardHub.KeyPressed -= OnKeyPressed;
        KeyboardHub.ClearPressedKeys();
    }

    private bool OnKeyPressed(Key key) => Listener.OnKeyPressed((GameKey)key);
}

/// <inheritdoc cref="ButtonManagerFactory" />
internal sealed class AvaloniaButtonManagerFactory : ButtonManagerFactory
{
    public override async Task<IButtonManager?> CreateAsync(AppSettings settings, IButtonManagerListener buttonManagerListener, IPlatformService platformService) =>
        settings.UsePlayersKeys switch
        {
            PlayerKeysModes.Keyboard => new KeyboardButtonManager(buttonManagerListener, settings.BuzzerCountdown),
            PlayerKeysModes.WebNew => await WebManagerNew.CreateAsync(settings.WebPort, buttonManagerListener, platformService),
            _ => await base.CreateAsync(settings, buttonManagerListener, platformService),
        };
}
