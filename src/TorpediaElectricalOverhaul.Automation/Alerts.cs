using Torpedia;
using Torpedia.App;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// Toasts that name a rule and what it did, at most one per rule in a game minute.
/// </summary>
internal static class Alerts
{
    // A game minute of device ticks.
    private const long _quietTicks = 600;

    private static readonly Dictionary<string, long> _last = [];

    public static Func<long> Now { get; set; } = () => GridTickManager.Ticks;

    /// <summary>
    /// Shows a toast that goes to the vessel's active server when clicked.
    /// </summary>
    public static Action<string, string> Show { get; set; } = (title, body) => Toasts.ShowText(ToastLevel.Info, title, body, default, Server());

    public static void Raise(string rule, string text)
    {
        var now = Now();
        // A loaded game can count from an earlier tick.
        if (_last.TryGetValue(rule, out var last) && now >= last && now - last < _quietTicks)
        {
            return;
        }

        _last[rule] = now;
        Show(rule, text);
    }

    private static ToastTarget Server() =>
        ToastTarget.Of(GameManager.PlayerSubmarine?.Devices.OfType<AutomationServer>().FirstOrDefault(server => server.ServerState == "Active")!);
}

/// <summary>
/// Raises one of a fixed set of alerts. The argument is the index of the alert.
/// </summary>
internal sealed class AlertCommand : Command
{
    public const string Name = "electrical-overhaul-automation.alert";

    public const double Fire = 0;

    private static readonly (string Rule, string Text)[] _alerts = [("Sprinkler pumps at fire", "Fire aboard: sprinkler pumps held on.")];

    public override string Id => Name;

    public override IReadOnlyList<ParamSpec> Parameters { get; } =
        [new("Alert", ValueKind.Choice, Choices: [.. _alerts.Select(alert => alert.Rule)])];

    public override void Run(in RuleContext context, IReadOnlyList<double> args)
    {
        var (rule, text) = _alerts[(int)args[0]];
        Alerts.Raise(rule, text);
    }
}
