namespace LiquidShell.Core.Media;

/// <summary>Программа, которая сообщает Windows о музыке или видео.</summary>
public readonly record struct PlayerState(string Id, bool IsPlaying)
{
    /// <summary>Какую программу показывать: ту, что звучит; если все молчат, остаётся прежняя.</summary>
    /// <param name="current">Программа, которую главной считает Windows.</param>
    /// <param name="followed">Программа, которую показывали до этого.</param>
    /// <returns>Номер в списке; −1, если показывать нечего.</returns>
    public static int Choose(IReadOnlyList<PlayerState> players, string? current, string? followed)
    {
        var best = (Place: -1, Score: -1);
        for (var i = 0; i < players.Count; i++)
        {
            var player = players[i];
            var score = (player.IsPlaying ? 4 : 0) + (player.IsPlaying && player.Id == current ? 2 : 0) + (player.Id == followed ? 2 : 0) + (player.Id == current ? 1 : 0);
            if (score > best.Score)
            {
                best = (i, score);
            }
        }

        return best.Place;
    }
}
