using System.Globalization;
using System.Text.RegularExpressions;
using TUnit.Core.Interfaces;

namespace TorpediaElectricalOverhaul.InGameTests;

/// <summary>
/// One run of the game with both mods installed, driven through its console. Its output is also kept in run/ingame.log
/// beside the tests.
/// </summary>
public sealed partial class GameSession : IAsyncInitializer, IAsyncDisposable
{
    /// <summary>
    /// The world <see cref="TestWorld"/> makes.
    /// </summary>
    public const string Ship = "EO Test Ship";

    /// <summary>
    /// The world tests save to. It is deleted when the session ends, since the game's Continue opens the newest world.
    /// </summary>
    public const string Scratch = "EO Temporary Test World";

    /// <summary>
    /// Ends when the game has closed, whoever closed it.
    /// </summary>
    public Task Closed => _output;

    public async Task InitializeAsync()
    {
        Deploy();
        Start();
        await WaitFor("menu on screen", 0, 60);
        await Send("autosave off");
    }

    /// <summary>
    /// Loads and unpauses a world. The game refuses either command while it is busy, so each is repeated until it works.
    /// </summary>
    public async Task Load(string world)
    {
        await SendUntil($"load {world} head", "loaded game", 10, 12);
        await SendUntil("paused off", "unpaused", 1, 30);
        // A test that sped the game up must not leave the next one fast.
        await Send("timescale 1");
    }

    public async Task<Match> Ask(string command, string pattern, int seconds = 10)
    {
        int from = Mark();
        await Send(command);
        return await WaitFor(pattern, from, seconds);
    }

    /// <summary>
    /// Asks for the state until a line of it matches.
    /// </summary>
    public Task<Match> Until(string pattern, int seconds = 30) => SendUntil("eostate", "eo test: .*" + pattern, 1, seconds);

    /// <summary>
    /// The line of the current state that matches.
    /// </summary>
    public async Task<string> Line(string pattern)
    {
        int from = Mark();
        await Send("eostate");
        await WaitFor("state: end", from, 10);
        return Lines().Skip(from).First(line => Regex.IsMatch(line, "eo test: .*" + pattern));
    }

    /// <summary>
    /// The matches of every line of the current state that has one.
    /// </summary>
    public async Task<IReadOnlyList<Match>> All(string pattern)
    {
        int from = Mark();
        await Send("eostate");
        await WaitFor("state: end", from, 10);
        return [.. Lines().Skip(from).Select(line => Regex.Match(line, "eo test: .*" + pattern)).Where(match => match.Success)];
    }

    public async Task<string> Id(string type) => (await Until($@"device: {type} id=(\d+)")).Groups[1].Value;

    public async Task<double> Number(string name, string line) =>
        double.Parse(Regex.Match(await Line(line), $@"\b{name}=([-\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);

    public async ValueTask DisposeAsync()
    {
        if (_game is null)
        {
            return;
        }
        if (!_output.IsCompleted)
        {
            await Send("quit");
            await _output.WaitAsync(TimeSpan.FromSeconds(30));
        }
        _game.Dispose();
        string scratch = Path.Combine(GameDir, "UserData", "Saves", Scratch);
        if (Directory.Exists(scratch))
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}
