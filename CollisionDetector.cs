namespace CityConnection;

public sealed class CollisionDetector
{
    public IReadOnlyList<PlayerState> UpdatePositions(List<PlayerState> players, GameMap map)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(map);
//Закрашивание текущих позиций (до движения)
        foreach (var player in players)
        {
            map.PaintCell(player.X, player.Y, player.Floor);
        }
//Движение каждого игрока
        var deadPlayers = new List<PlayerState>();
        foreach (var player in players)
        {
            if (player.IsFinished || player.IsDead)
            {
                continue;
            }

            var nextX = player.X;
            var nextY = player.Y;
            var isMoving = true;

            switch (player.Direction)
            {
                case Direction.Up:
                    nextY--;
                    break;
                case Direction.Down:
                    nextY++;
                    break;
                case Direction.Left:
                    nextX--;
                    break;
                case Direction.Right:
                    nextX++;
                    break;
                case Direction.None:
                    isMoving = false;
                    break;
                default:
                    player.Direction = Direction.None;
                    continue;
            }

            if (!map.IsInsideBounds(nextX, nextY)
                || (isMoving && map.IsPainted(nextX, nextY, player.Floor)))
            {
                MarkPlayerDead(player);
                deadPlayers.Add(player);
                continue;
            }

            player.X = nextX;
            player.Y = nextY;
            if (isMoving)
            {
                player.Score++;
            }
        }
//Закрашивание новых позиций (после движения)
        foreach (var player in players)
        {
            map.PaintCell(player.X, player.Y, player.Floor);
        }

        return deadPlayers;
    }
//пометка игрока мертвым
    private static void MarkPlayerDead(PlayerState player)
    {
        player.Direction = Direction.None;
        player.IsFinished = true;
        player.IsDead = true;
        player.Color = "#808080";
    }
}
