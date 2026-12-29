namespace TorpediaElectricalOverhaul.Automation;

internal enum EmergencyState
{
    /// <summary>
    /// Waiting for the charge to run low.
    /// </summary>
    Armed,

    Counting,

    /// <summary>
    /// The ballast tanks are on, and the blow is ordered at the next step.
    /// </summary>
    Powering,

    Surfacing,

    /// <summary>
    /// Surfaced, cancelled, skipped or handed back. Arms again once the charge recovers.
    /// </summary>
    Stood,
}

/// <summary>
/// What the emergency needs of the vessel.
/// </summary>
internal interface IEmergencyVessel
{
    bool IsDocked { get; }

    bool IsSurfaced { get; }

    bool IsAnchored { get; }

    bool HasBallastTank { get; }

    /// <summary>
    /// Whether blowing every tank would not lift the hull.
    /// </summary>
    bool TooHeavyToRise { get; }

    /// <summary>
    /// The charge a full blow of every tank draws, in the unit batteries store.
    /// </summary>
    double BlowEnergy { get; }

    void SlowGame();

    /// <summary>
    /// Shows the countdown with its cancel button, or updates it.
    /// </summary>
    void ShowCountdown(int seconds);

    void CloseCountdown();

    void SwitchTanksOn();

    void Blow();

    void Alert(string text);
}

/// <summary>
/// Sheds loads, counts down and surfaces the vessel when its batteries run low and no generator keeps up. One per
/// vessel. It is not saved: the shed devices carry a mark, and come back once the charge recovers. Until then a
/// shed device switched on by hand is shed again.
/// </summary>
internal sealed class LowPowerEmergency(IEmergencyVessel vessel)
{
    public const string ShedMark = "shed";

    public const int CountdownSeconds = 30;

    private const int _sustainSeconds = 5;

    // The charge ratio above which loads come back, however low the player's threshold is.
    private const double _recovery = 0.3;

    // A battery bank too small for two blows would otherwise set a threshold that no charge can recover above.
    private const double _highestThreshold = 0.9;

    private int _lowSeconds;

    private double? _charge;

    private double _limit;

    public EmergencyState State { get; private set; }

    public int SecondsLeft { get; private set; }

    /// <summary>
    /// Whether the emergency has started and the charge has not recovered since.
    /// </summary>
    public bool Active => State != EmergencyState.Armed;

    /// <summary>
    /// What an emergency that is switched on is doing, for the window.
    /// </summary>
    public string Status => State switch
    {
        EmergencyState.Counting => $"Surfacing in {SecondsLeft} s.",
        EmergencyState.Powering or EmergencyState.Surfacing => "Surfacing now.",
        EmergencyState.Stood => $"Stood down until the batteries are above {Percent(Math.Max(_recovery, _limit))}.",
        _ when _charge is null => "Waiting for a powered server.",
        _ when _charge >= _limit => $"Ready: batteries {Percent(_charge.Value)}, starts below {Percent(_limit)}.",
        _ when _lowSeconds > 0 => $"Batteries low at {Percent(_charge.Value)}: about to start.",
        _ => $"Batteries low at {Percent(_charge.Value)}: waiting, as the generators are keeping up.",
    };

    /// <summary>
    /// One step, a game second after the last.
    /// </summary>
    /// <param name="threshold">The player's charge ratio threshold, or null when the emergency is off.</param>
    /// <param name="server">The server, whose networks give the charge.</param>
    /// <param name="devices">Every powered device of the vessel.</param>
    /// <param name="power">The registered power setting.</param>
    public void Step(double? threshold, IIdleDevice server, IReadOnlyCollection<IIdleDevice> devices, PowerSetting power)
    {
        if (threshold is not { } chosen)
        {
            Recover(devices, "Low power emergency switched off.");
            _lowSeconds = 0;
            _charge = null;
            return;
        }

        var networks = server.Networks;
        var charge = GeneratorControl.Cover(networks, GeneratorControl.ReserveIds);
        var capacity = networks
            .SelectMany(network => network)
            .Where(battery => !GeneratorControl.ReserveIds.Contains(battery.Id) && battery.Supplying)
            .Distinct()
            .Sum(battery => battery.Capacity);
        var limit = capacity > 0 ? Math.Min(Math.Max(chosen, 2 * vessel.BlowEnergy / capacity), _highestThreshold) : chosen;
        // A generator that runs but cannot cover the draw leaves the batteries to make up the rest.
        var losing = !server.NetworkGenerating || charge < _charge;
        _charge = charge;
        _limit = limit;
        if (charge > Math.Max(_recovery, limit))
        {
            _lowSeconds = 0;
            // A blow about to be ordered is not stopped, though the loads come back.
            if (State == EmergencyState.Powering)
            {
                Restore(devices);
            }
            else
            {
                Recover(devices, "Power recovered. Surfacing called off.");
            }
        }
        else if (Active)
        {
            Shed(devices.Where(device => !device.IsInUse));
        }

        switch (State)
        {
            case EmergencyState.Armed:
                if (charge >= limit || !losing)
                {
                    _lowSeconds = 0;
                    break;
                }

                if (++_lowSeconds > _sustainSeconds)
                {
                    Trigger(devices);
                }

                break;
            case EmergencyState.Counting:
                if (--SecondsLeft > 0)
                {
                    vessel.ShowCountdown(SecondsLeft);
                    break;
                }

                vessel.CloseCountdown();
                if (!Skipped())
                {
                    vessel.SwitchTanksOn();
                    State = EmergencyState.Powering;
                }

                break;
            case EmergencyState.Powering:
                vessel.Blow();
                State = EmergencyState.Surfacing;
                vessel.Alert("Emergency blow ordered.");
                break;
            case EmergencyState.Surfacing:
                if (vessel.IsSurfaced)
                {
                    State = EmergencyState.Stood;
                    vessel.Alert("The vessel has surfaced.");
                }

                break;
        }
    }

    /// <summary>
    /// Sheds the loads and starts the countdown, or says why the vessel will not surface.
    /// </summary>
    public void Trigger(IReadOnlyCollection<IIdleDevice> devices)
    {
        _lowSeconds = 0;
        Shed(devices);
        vessel.Alert("Power is low: non-essential loads shed.");
        if (!Skipped())
        {
            State = EmergencyState.Counting;
            SecondsLeft = CountdownSeconds;
            vessel.SlowGame();
            vessel.ShowCountdown(SecondsLeft);
        }
    }

    /// <summary>
    /// Calls off the countdown. Returns false when none is running.
    /// </summary>
    public bool Cancel()
    {
        if (State != EmergencyState.Counting)
        {
            return false;
        }

        vessel.CloseCountdown();
        State = EmergencyState.Stood;
        vessel.Alert("Surfacing cancelled.");
        return true;
    }

    /// <summary>
    /// Stands down because the player took the ballast.
    /// </summary>
    public void HandBack()
    {
        if (State is EmergencyState.Armed or EmergencyState.Stood)
        {
            return;
        }

        if (State == EmergencyState.Counting)
        {
            vessel.CloseCountdown();
        }

        State = EmergencyState.Stood;
        vessel.Alert("You have the ballast. Automatic surfacing stood down.");
    }

    private static string Percent(double ratio) => $"{(int)Math.Round(ratio * 100)}%";

    private bool Skipped()
    {
        var why = vessel.IsDocked ? "the vessel is docked"
            : vessel.IsSurfaced ? "the vessel is already surfaced"
            : !vessel.HasBallastTank ? "there is no ballast tank"
            : vessel.IsAnchored ? "the vessel is anchored"
            : vessel.TooHeavyToRise ? "the hull is too heavy to rise"
            : null;
        if (why is null)
        {
            return false;
        }

        State = EmergencyState.Stood;
        vessel.Alert($"Not surfacing: {why}.");
        return true;
    }

    private void Recover(IReadOnlyCollection<IIdleDevice> devices, string calledOff)
    {
        if (State == EmergencyState.Counting)
        {
            vessel.CloseCountdown();
            vessel.Alert(calledOff);
        }

        State = EmergencyState.Armed;
        Restore(devices);
    }

    private static void Shed(IEnumerable<IIdleDevice> devices)
    {
        foreach (var device in devices)
        {
            if (device.Auto && device.IsOn && device.CanSwitch && device.IsSheddable)
            {
                device.IsOn = false;
                device.Mark = ShedMark;
            }
        }
    }

    private static void Restore(IReadOnlyCollection<IIdleDevice> devices)
    {
        foreach (var device in devices)
        {
            if (device.Auto && device.Mark == ShedMark && device.CanSwitch)
            {
                device.IsOn = true;
                device.Mark = "";
            }
        }
    }
}
