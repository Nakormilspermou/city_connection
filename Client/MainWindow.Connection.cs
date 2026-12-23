using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using CityConnection;

namespace CityConnection.Client;

public partial class MainWindow
{
    // Подключение к серверу и авторизация игрока.
    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IPAddress.TryParse(IpAddressTextBox.Text.Trim(), out var address))
        {
            SetStatus("Введите корректный IP-адрес.", isConnected: false);
            return;
        }

        ConnectButton.IsEnabled = false;
        SetStatus("Подключение...", isConnected: false);
        var client = new NetworkClient();

        try
        {
            await client.ConnectAsync(address, ServerPort);
            _client?.Dispose();
            _client = client;
            _isInGame = false;
            _isSpectating = false;
            _isAuthenticated = false;
            _isAuthenticating = false;
            _hasShownGameResult = false;
            _gameId = null;
            _playerId = null;
            _playerNames.Clear();
            client.OnMessageReceived += message =>
                Dispatcher.InvokeAsync(() => HandleMessage(client, message));
            JoinButton.IsEnabled = true;
            SetStatus($"Подключен к {address}:{ServerPort}", isConnected: true);
            _ = ObserveReceiveLoopAsync(client);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException)
        {
            client.Dispose();
            SetStatus($"Не удалось подключиться: {exception.Message}", isConnected: false);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private async void JoinButton_Click(object sender, RoutedEventArgs e)
    {
        var nickname = NicknameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(nickname))
        {
            SetStatus("Введите никнейм.", isConnected: _client?.IsConnected == true);
            return;
        }

        var client = _client;
        if (client is null || !client.IsConnected)
        {
            SetStatus("Сначала подключитесь к серверу.", isConnected: false);
            return;
        }

        if (_isAuthenticated || _isAuthenticating)
        {
            return;
        }

        JoinButton.IsEnabled = false;
        _isAuthenticating = true;
        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "AUTH_LOGIN",
                Payload = JsonSerializer.SerializeToElement(new { nickname })
            });
            SetStatus("Запрос авторизации отправлен.", isConnected: true);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            _isAuthenticating = false;
            client.Disconnect();
            SetStatus($"Не удалось отправить запрос: {exception.Message}", isConnected: false);
        }
        finally
        {
            JoinButton.IsEnabled = client.IsConnected && !_isAuthenticated && !_isAuthenticating;
        }
    }
}
