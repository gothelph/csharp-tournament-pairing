using System.Numerics;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length != 1 || args[0] is "-h" or "--help")
{
    Console.WriteLine("dotnet run -- tournament.json");
    return args.Length == 1 ? 0 : 2;
}

try
{
    using var input = File.OpenRead(args[0]);
    var tournament = JsonSerializer.Deserialize<Tournament>(input, JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Ожидается JSON с участниками и прошедшими турами.");
    var result = Pairing.NextRound(tournament);
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerOptions.Web)
    {
        WriteIndented = true
    }));
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                              ArgumentException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine($"Ошибка турнира — {error.Message}");
    return 1;
}

sealed record Tournament(string[] Players, Game[][]? Rounds);
sealed record Game(string Left, string? Right, string Result);
sealed record Score(string Name, int Points, int Byes);
sealed record Match(string Left, string Right, bool Rematch);
sealed record Round(Score[] Standings, Match[] Pairs, string? Bye, int Rematches, int ScoreGap);
readonly record struct Choice(int Repeats, int Gap, int Partner);

static class Pairing
{
    public static Round NextRound(Tournament tournament)
    {
        if (tournament.Players is not { Length: >= 2 and <= 18 } players ||
            players.Any(name => string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 80) ||
            players.Distinct(StringComparer.Ordinal).Count() != players.Length ||
            tournament.Rounds is { Length: > 1000 })
            throw new InvalidDataException("Нужны от 2 до 18 уникальных участников и до 1000 сыгранных туров.");

        var scores = players.ToDictionary(name => name, name => new Score(name, 0, 0), StringComparer.Ordinal);
        var seen = new HashSet<(string, string)>();
        foreach (var round in tournament.Rounds ?? [])
        {
            if (round is null)
                throw new InvalidDataException("Пустой тур.");
            var played = new HashSet<string>(StringComparer.Ordinal);
            var byes = 0;
            foreach (var game in round)
            {
                if (game is null || game.Left is null || !scores.ContainsKey(game.Left) || !played.Add(game.Left))
                    throw new InvalidDataException("Участник не найден или указан дважды в одном туре.");
                if (game.Result == "bye" && game.Right is null && byes++ == 0)
                {
                    var value = scores[game.Left];
                    scores[game.Left] = value with { Points = value.Points + 3, Byes = value.Byes + 1 };
                    continue;
                }

                if (game.Right is null || !scores.ContainsKey(game.Right) || !played.Add(game.Right) ||
                    game.Result is not ("left" or "right" or "draw"))
                    throw new InvalidDataException("Некорректная пара, результат или пропуск тура.");
                AddPoints(game.Left, game.Result == "left" ? 3 : game.Result == "draw" ? 1 : 0);
                AddPoints(game.Right, game.Result == "right" ? 3 : game.Result == "draw" ? 1 : 0);
                seen.Add(Key(game.Left, game.Right));
            }
        }

        var standings = scores.Values.OrderByDescending(score => score.Points)
            .ThenBy(score => score.Name, StringComparer.Ordinal).ToArray();
        var bye = players.Length % 2 == 0 ? null : standings.OrderBy(score => score.Byes)
            .ThenBy(score => score.Points).ThenBy(score => score.Name, StringComparer.Ordinal).First().Name;
        var pool = standings.Where(score => score.Name != bye).ToArray();
        var mask = (1 << pool.Length) - 1;
        var memo = new Choice?[mask + 1];
        var optimum = Solve(mask);
        var matches = new List<Match>();
        while (mask != 0)
        {
            var first = BitOperations.TrailingZeroCount((uint)mask);
            var second = Solve(mask).Partner;
            matches.Add(new Match(pool[first].Name, pool[second].Name, WasMatch(first, second)));
            mask ^= (1 << first) | (1 << second);
        }
        return new Round(standings, matches.ToArray(), bye, optimum.Repeats, optimum.Gap);

        void AddPoints(string name, int points)
        {
            var entry = scores[name];
            scores[name] = entry with { Points = entry.Points + points };
        }

        bool WasMatch(int first, int second) => seen.Contains(Key(pool[first].Name, pool[second].Name));

        Choice Solve(int remaining)
        {
            if (remaining == 0)
                return new Choice(0, 0, -1);
            if (memo[remaining] is { } cached)
                return cached;

            var first = BitOperations.TrailingZeroCount((uint)remaining);
            var others = remaining ^ (1 << first);
            var best = new Choice(int.MaxValue, int.MaxValue, -1);
            for (var second = first + 1; second < pool.Length; second++)
            {
                if ((others & (1 << second)) == 0)
                    continue;
                var rest = Solve(others ^ (1 << second));
                var repeats = rest.Repeats + (WasMatch(first, second) ? 1 : 0);
                var gap = rest.Gap + Math.Abs(pool[first].Points - pool[second].Points);
                if (repeats < best.Repeats || repeats == best.Repeats && gap < best.Gap)
                    best = new Choice(repeats, gap, second);
            }
            memo[remaining] = best;
            return best;
        }
    }

    private static (string, string) Key(string first, string second) =>
        StringComparer.Ordinal.Compare(first, second) < 0 ? (first, second) : (second, first);
}
