using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Shapes;
using CityConnection;

namespace CityConnection.Client;

public partial class MainWindow : Window
{
    private const int ServerPort = 5000;
    private NetworkClient? _client;

    public MainWindow()
    {
        InitializeComponent();
    }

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

        JoinButton.IsEnabled = false;
        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "AUTH_LOGIN",
                Payload = JsonSerializer.SerializeToElement(new { nickname })
            });
            await client.SendAsync(new NetworkMessage
            {
                Type = "GAME_JOIN",
                Payload = JsonSerializer.SerializeToElement(new { })
            });
            SetStatus("Запрос на вход в игру отправлен.", isConnected: true);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException
            or ObjectDisposedException)
        {
            client.Disconnect();
            SetStatus($"Не удалось отправить запрос: {exception.Message}", isConnected: false);
        }
        finally
        {
            JoinButton.IsEnabled = client.IsConnected;
        }
    }

    private async Task ObserveReceiveLoopAsync(NetworkClient client)
    {
        try
        {
            await client.ReceiveLoopAsync();
            if (client.IsConnected)
            {
                client.Disconnect();
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(client, _client))
                    {
                        SetStatus("Соединение с сервером закрыто.", isConnected: false);
                    }
                });
            }
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidDataException or JsonException)
        {
            client.Disconnect();
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(client, _client))
                {
                    SetStatus($"Ошибка соединения: {exception.Message}", isConnected: false);
                }
            });
        }
    }

    private void HandleMessage(NetworkClient client, NetworkMessage message)
    {
        if (!ReferenceEquals(client, _client))
        {
            return;
        }

        if (message.Type == "AUTH_RESULT")
        {
            var success = message.Payload.ValueKind == JsonValueKind.Object
                && message.Payload.TryGetProperty("success", out var successValue)
                && successValue.ValueKind == JsonValueKind.True;
            if (!success)
            {
                var error = message.Payload.ValueKind == JsonValueKind.Object
                    && message.Payload.TryGetProperty("error", out var errorValue)
                    ? errorValue.GetString()
                    : null;
                SetStatus(error ?? "Не удалось войти.", isConnected: true);
            }
        }
        else if (message.Type == "GAME_JOINED")
        {
            SetStatus("Вы вошли в игру.", isConnected: true);
        }
        else if (message.Type == "ERROR")
        {
            var error = message.Payload.ValueKind == JsonValueKind.Object
                && message.Payload.TryGetProperty("error", out var errorValue)
                ? errorValue.GetString()
                : null;
            SetStatus(error ?? "Сервер отклонил запрос.", isConnected: true);
        }
    }

    private void SetStatus(string text, bool isConnected)
    {
        StatusText.Text = text;
        ConnectionIndicator.Fill = isConnected
            ? System.Windows.Media.Brushes.ForestGreen
            : System.Windows.Media.Brushes.Gray;
        JoinButton.IsEnabled = isConnected;
    }

    protected override void OnClosed(EventArgs e)
    {
        _client?.Dispose();
        base.OnClosed(e);
    }
}
