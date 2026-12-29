namespace TorpediaElectricalOverhaul.InGameTests;

// Plan 1.1, and the save and load checks its later plans rest on.
[RequiresGame]
[NotInParallel]
[ClassDataSource<GameSession>(Shared = SharedType.PerTestSession)]
public sealed class ServerTests(GameSession game)
{
    [Before(Test)]
    public Task LoadShip() => game.Load(GameSession.Ship);

    [Test]
    public async Task A_server_runs_with_Core_and_draws_more_while_it_acts()
    {
        await game.Until(@"state: server .*status=Active on=True powered=True draw=5 base=5 peak=10");

        // Releasing the sonar is a switch, which the server acts on.
        await game.Ask("eorule sonar off 0", "rule: sonar");

        await game.Until(@"state: server .*draw=1[02]\b", 20);
    }

    [Test]
    public async Task Rules_marks_and_switches_by_hand_survive_a_save_and_load()
    {
        string light = await game.Id("Light");
        await game.Ask($"eoauto {light} false", "auto: .*auto=False");
        await game.Ask("eorule emergency when 0.33", "rule: emergency");
        await game.Ask($"eoswitch {light} off", "switch: Light .*on=False");
        await game.Until(@"device: Sonar .*on=False .*mark=sonar");

        await game.Ask($"save {GameSession.Scratch}", $"saved game '{GameSession.Scratch.ToLowerInvariant()}'");
        await game.Load(GameSession.Scratch);

        await game.Until("state: server .*Value=\"0.33\"");
        await Task.Delay(3000);
        await game.Until(@"device: Light .*on=False .*mark= .*auto=False");
        await game.Until(@"device: Sonar .*on=False .*mark=sonar");
    }

    [Test]
    public async Task Devices_marked_by_retired_rules_are_switched_back_on()
    {
        (string Type, string Mark)[] marked =
        [
            ("Light", "idle"), ("ManufacturingDevice", "crew"), ("Helm", "helm"),
            ("Refrigerator", "standby"), ("OxygenStation", "docked"),
        ];
        foreach ((string type, string mark) in marked)
        {
            string id = await game.Id(type);
            await game.Ask($"eoswitch {id} off", "switch: ");
            await game.Ask($"eomark {id} {mark}", $"mark: .*mark={mark}");
        }

        foreach ((string type, _) in marked)
        {
            await game.Until($@"device: {type} .*on=True .*mark= ");
        }
    }

    [Test]
    public async Task A_spare_copies_the_settings_and_takes_over_while_the_first_is_off()
    {
        string first = await game.Id("AutomationServer");
        await game.Ask("eorule emergency when 0.33", "rule: emergency");
        string spare = (await game.Ask("eoplace ElectricalOverhaul.AutomationServer 28 2", @"place: built .*id=(\d+)")).Groups[1].Value;
        await game.Until($"state: server id={first} status=Active");

        await game.Ask($"eoswitch {first} off", "switch: ");

        await game.Until($"state: server id={spare} status=Active .*Value=\"0.33\"");
        await game.Ask($"eoswitch {first} on", "switch: ");
        await game.Until($"state: server id={first} status=Active");
    }
}
