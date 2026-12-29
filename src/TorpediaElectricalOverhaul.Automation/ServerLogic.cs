using System.Globalization;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// The server's decisions that need no game objects.
/// </summary>
internal static class ServerLogic
{
    /// <summary>
    /// The id of the server that runs the vessel: the lowest among the powered ones.
    /// </summary>
    public static long? ActiveId(IEnumerable<(long Id, bool Powered)> servers) =>
        servers.Where(server => server.Powered).Min(server => (long?)server.Id);

    // 5 game seconds of device ticks. An active server evaluates every 10.
    private const long _unattendedTicks = 50;

    /// <summary>
    /// Whether no server has evaluated for so long that nothing will release what one held off.
    /// </summary>
    public static bool Unattended(long now, long lastEvaluation) => now - lastEvaluation >= _unattendedTicks;

    /// <summary>
    /// A device's state for the window. <paramref name="mark"/> is why the mod switched it off.
    /// <paramref name="reserve"/> is whether it is in the reserve battery list. <paramref name="draw"/> is the power it
    /// draws now, or null for a device that never draws any.
    /// </summary>
    public static string DeviceState(bool on, string mark, bool auto, bool reserve = false, float? draw = null, bool standby = false) =>
        on ? (standby ? "Standby" : !auto ? "On, Manual" : reserve ? "On, Reserve" : "On")
            + (draw is { } power ? string.Create(CultureInfo.InvariantCulture, $" {power:0.##} kW") : "")
        : !auto ? "Off, Manual"
        : mark switch
        {
            "" => "Off",
            "shed" => "Off: load shed",
            DepthRules.Lights or DepthRules.UnderwaterLights => "Off: lighting rule",
            _ => $"Off: {mark}",
        };

    /// <summary>
    /// What a generator is doing, for the window.
    /// </summary>
    /// <param name="auto">Whether the rules control it.</param>
    /// <param name="on">Whether it is switched on.</param>
    /// <param name="mark">Why the mod switched it off.</param>
    /// <param name="obstacle">Why it cannot run even when switched on, or null when it can.</param>
    /// <param name="share">The share of full output it runs at.</param>
    /// <param name="docked">Whether it is controlled and the vessel is docked.</param>
    /// <param name="full">The power it delivers at full output, in the unit the game shows.</param>
    public static string GeneratorState(bool auto, bool on, string mark, string? obstacle, float share, bool docked, float full) =>
        obstacle is not null ? $"Cannot run: {obstacle}"
        : !on ? DeviceState(on, mark, auto)
        : docked ? "Docked: batteries charge free"
        : share < GeneratorPower.IdleShare ? "Idle: no demand"
        : string.Create(CultureInfo.InvariantCulture, $"Running {share * full:0.#} of {full:0.#} kW ({Math.Max(1, (int)MathF.Round(share * 100))}%)");
}

/// <summary>
/// Picking a thing in the world for a server: the next thing selected besides the server ends the pick.
/// </summary>
internal sealed class DevicePick
{
    private object? _server;

    /// <summary>
    /// Whether a pick is waiting for a click.
    /// </summary>
    public bool Active => _server is not null;

    /// <summary>
    /// Starts picking for <paramref name="server"/>, or stops.
    /// </summary>
    public void Toggle(object server) => _server = Active ? null : server;

    /// <summary>
    /// Takes the game's current selection. Returns the server picked for when a wanted thing was selected, and null
    /// otherwise. Selecting anything else, or nothing, stops the pick.
    /// </summary>
    public object? Observe(object? selected, Func<object, object, bool> wanted)
    {
        if (_server is not { } server || ReferenceEquals(selected, server))
        {
            return null;
        }

        _server = null;
        return selected is not null && wanted(server, selected) ? server : null;
    }
}

/// <summary>
/// Times a server's evaluations (once per game second) and its burst of power draw.
/// </summary>
internal sealed class ServerClock
{
    private const float _burstSeconds = 2f;

    // Half a device tick, which absorbs the error of summing tick lengths.
    private const float _slack = 0.05f;

    private float _sinceEvaluation;

    private float _burstLeft;

    public bool Bursting => _burstLeft > _slack;

    /// <summary>
    /// Moves the clock on by one tick. Returns true when an evaluation is due.
    /// </summary>
    public bool Advance(float delta)
    {
        _burstLeft = MathF.Max(0f, _burstLeft - delta);
        _sinceEvaluation += delta;
        if (_sinceEvaluation < 1f - _slack)
        {
            return false;
        }

        _sinceEvaluation -= 1f;
        return true;
    }

    public void Burst() => _burstLeft = _burstSeconds;
}
