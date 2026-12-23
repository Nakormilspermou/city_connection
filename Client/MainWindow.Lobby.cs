using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CityConnection;

namespace CityConnection.Client;

public partial class MainWindow
{
    // Таблица рекордов и действия в лобби.
    private async void ScoresButton_Click(object sender, RoutedEventArgs e)
    {
        AchievementsListBox.Visibility = Visibility.Collapsed;

        var client = _client;
        if (client is null || !client.IsConnected)
        {
            SetStatus("Сначала подключитесь к серверу.", isConnected: false);
            return;
        }

        ScoresDataGrid.Visibility = Visibility.Visible;
        CloseScoresButton.Visibility = Visibility.Visible;

        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "GET_SCORES",
                Payload = JsonSerializer.SerializeToElement(new { })
            });
            SetStatus("Запрос таблицы рекордов отправлен.", isConnected: true);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            client.Disconnect();
            SetStatus($"Не удалось запросить таблицу рекордов: {exception.Message}", isConnected: false);
        }
    }

    private void CloseScoresButton_Click(object sender, RoutedEventArgs e)
    {
        ScoresDataGrid.Visibility = Visibility.Collapsed;
        CloseScoresButton.Visibility = Visibility.Collapsed;
    }

    private async void RefreshRoomsButton_Click(object sender, RoutedEventArgs e)
    {
        await RequestRoomListAsync();
    }

    private async void CreateGameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isJoiningRoom)
        {
            return;
        }

        var client = _client;
        if (!_isAuthenticated || client is null || !client.IsConnected)
        {
            SetStatus("Подключитесь и войдите, чтобы создать игру.",
                isConnected: client?.IsConnected == true);
            return;
        }

        _isJoiningRoom = true;
        SetStatus("Создание новой игры...", isConnected: true);
        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "GAME_JOIN",
                Payload = JsonSerializer.SerializeToElement(new { })
            });
            SetStatus("Запрос на создание игры отправлен.", isConnected: true);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            _isJoiningRoom = false;
            client.Disconnect();
            SetStatus($"Не удалось создать игру: {exception.Message}", isConnected: false);
        }
    }

    private async void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not GameRoomListItem room)
        {
            return;
        }

        await RequestRoomEntryAsync(room, spectate: false);
    }

    private async void SpectateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not GameRoomListItem room)
        {
            return;
        }

        await RequestRoomEntryAsync(room, spectate: true);
    }

    private async Task RequestRoomEntryAsync(GameRoomListItem room, bool spectate)
    {
        if (_isJoiningRoom)
        {
            return;
        }

        var client = _client;
        if (!_isAuthenticated || client is null || !client.IsConnected)
        {
            SetStatus(
                spectate
                    ? "Подключитесь и войдите, чтобы смотреть игру."
                    : "Подключитесь и войдите, чтобы присоединиться к комнате.",
                isConnected: client?.IsConnected == true);
            return;
        }

        _isJoiningRoom = true;
        SetStatus(
            spectate
                ? $"Подключение к просмотру комнаты {room.RoomId}..."
                : $"Подключение к комнате {room.RoomId}...",
            isConnected: true);
        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = spectate ? "SPECTATE_JOIN" : "GAME_JOIN",
                GameId = room.RoomId,
                Payload = JsonSerializer.SerializeToElement(new { })
            });
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            _isJoiningRoom = false;
            client.Disconnect();
            SetStatus(
                spectate
                    ? $"Не удалось подключиться к просмотру: {exception.Message}"
                    : $"Не удалось присоединиться к комнате: {exception.Message}",
                isConnected: false);
        }
    }

    private async void ReturnToLobbyButton_Click(object sender, RoutedEventArgs e)
    {
        var client = _client;
        if (client is null || !client.IsConnected)
        {
            SetStatus("Соединение с сервером недоступно.", isConnected: false);
            return;
        }

        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "LEAVE_ROOM",
                GameId = _gameId,
                Payload = JsonSerializer.SerializeToElement(new { })
            });
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            client.Disconnect();
            SetStatus($"Не удалось покинуть комнату: {exception.Message}", isConnected: false);
            return;
        }

        _isInGame = false;
        _isSpectating = false;
        _gameId = null;
        _hasShownGameResult = false;
        SpectatorLeaveButton.Visibility = Visibility.Collapsed;
        GameScreen.Visibility = Visibility.Collapsed;
        GameResultPanel.Visibility = Visibility.Collapsed;
        LobbyScreen.Visibility = Visibility.Visible;
        SetStatus("Вы вернулись в лобби.", isConnected: true);
        await RequestRoomListAsync();
    }

    private async Task RequestRoomListAsync()
    {
        var client = _client;
        if (!_isAuthenticated || client is null || !client.IsConnected)
        {
            SetStatus("Подключитесь и войдите, чтобы обновить список комнат.",
                isConnected: client?.IsConnected == true);
            return;
        }

        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "GAME_LIST_REQUEST",
                Payload = JsonSerializer.SerializeToElement(new { })
            });
            SetStatus("Запрос списка комнат отправлен.", isConnected: true);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            client.Disconnect();
            SetStatus($"Не удалось обновить список комнат: {exception.Message}", isConnected: false);
        }
    }
}
