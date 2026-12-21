using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CityConnection;

namespace CityConnection.Client;

public partial class MainWindow : Window
{
    // Параметры подключения и состояние текущей игровой сессии.
    private const int ServerPort = 5000;
    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private NetworkClient? _client;
    private readonly GameBoardRenderer _gameBoardRenderer;
    private readonly Dictionary<string, string> _playerNames = new(StringComparer.Ordinal);
    private bool _isInGame;
    private bool _isAuthenticated;
    private bool _isAuthenticating;
    private bool _isJoiningRoom;
    private bool _hasShownDeathMessage;
    private string? _gameId;
    private string? _playerId;

    // Инициализация окна и игрового поля.
    public MainWindow()
    {
        InitializeComponent();
        _gameBoardRenderer = new GameBoardRenderer
        {
            Width = 400,
            Height = 400
        };
        GameCanvas.Children.Add(_gameBoardRenderer);
    }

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
            _isAuthenticated = false;
            _isAuthenticating = false;
            _hasShownDeathMessage = false;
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

    // Таблица рекордов и действия в лобби.
    private async void ScoresButton_Click(object sender, RoutedEventArgs e)
    {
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

    private async void RoomListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RoomListBox.SelectedItem is not GameRoomListItem room || _isJoiningRoom)
        {
            return;
        }

        var client = _client;
        if (!_isAuthenticated || client is null || !client.IsConnected)
        {
            SetStatus("Подключитесь и войдите, чтобы присоединиться к комнате.",
                isConnected: client?.IsConnected == true);
            return;
        }

        _isJoiningRoom = true;
        SetStatus($"Подключение к комнате {room.RoomId}...", isConnected: true);
        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "GAME_JOIN",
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
            SetStatus($"Не удалось присоединиться к комнате: {exception.Message}", isConnected: false);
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
        GameScreen.Visibility = Visibility.Collapsed;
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

    // Получение и обработка сообщений сервера.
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

        if (message.Type == "GAME_STATE")
        {
            var state = message.Payload.Deserialize<GameStatePayload>(PayloadJsonOptions)
                ?? throw new JsonException("GAME_STATE payload was empty.");
            UpdateGameState(state);
        }
        else if (message.Type == "AUTH_RESULT")
        {
            _isAuthenticating = false;
            var success = message.Payload.ValueKind == JsonValueKind.Object
                && message.Payload.TryGetProperty("success", out var successValue)
                && successValue.ValueKind == JsonValueKind.True;
            if (!success)
            {
                _isAuthenticated = false;
                var error = message.Payload.ValueKind == JsonValueKind.Object
                    && message.Payload.TryGetProperty("error", out var errorValue)
                    ? errorValue.GetString()
                    : null;
                SetStatus(error ?? "Не удалось войти.", isConnected: true);
            }
            else
            {
                _isAuthenticated = true;
                _playerId = message.PlayerId;
                var playerName = GetStringProperty(message.Payload, "playerName")
                    ?? NicknameTextBox.Text.Trim();
                if (!string.IsNullOrWhiteSpace(_playerId))
                {
                    _playerNames[_playerId] = playerName;
                }

                GameScreen.Visibility = Visibility.Collapsed;
                DeathActionsPanel.Visibility = Visibility.Collapsed;
                LobbyScreen.Visibility = Visibility.Visible;
                SetStatus("Вы вошли. Выберите комнату или создайте игру.", isConnected: true);
                _ = RequestRoomListAsync();
            }
        }
        else if (message.Type == "GAME_JOINED")
        {
            _isInGame = true;
            _isJoiningRoom = false;
            _hasShownDeathMessage = false;
            _gameId = message.GameId;
            CurrentScoreTextBlock.Text = "Счёт: —";
            RoomListBox.IsEnabled = true;
            RoomListBox.SelectedItem = null;
            RefreshRoomsButton.IsEnabled = true;
            CreateGameButton.IsEnabled = true;
            DeathActionsPanel.Visibility = Visibility.Collapsed;
            LobbyScreen.Visibility = Visibility.Collapsed;
            GameScreen.Visibility = Visibility.Visible;
            GameCanvas.Focus();
            SetStatus("Вы вошли в игру.", isConnected: true);
        }
        else if (message.Type == "SCORES_LIST")
        {
            var scores = message.Payload.Deserialize<ScoresListPayload>(PayloadJsonOptions)
                ?? throw new JsonException("SCORES_LIST payload was empty.");
            ScoresDataGrid.ItemsSource = null;
            ScoresDataGrid.ItemsSource = scores.Scores;
        }
        else if (message.Type == "GAME_LIST_RESPONSE")
        {
            var response = message.Payload.Deserialize<GameListResponsePayload>(PayloadJsonOptions)
                ?? throw new JsonException("GAME_LIST_RESPONSE payload was empty.");
            if (response.Rooms is null
                || response.Rooms.Any(room =>
                    room is null
                    || string.IsNullOrWhiteSpace(room.RoomId)
                    || room.PlayerCount < 0))
            {
                throw new JsonException("GAME_LIST_RESPONSE payload contained invalid rooms.");
            }

            RoomListBox.ItemsSource = null;
            RoomListBox.ItemsSource = response.Rooms;
        }
        else if (message.Type == "CHAT_MESSAGE")
        {
            var sender = GetStringProperty(message.Payload, "sender");
            var text = GetStringProperty(message.Payload, "text");
            if (string.IsNullOrWhiteSpace(sender) || string.IsNullOrWhiteSpace(text))
            {
                SetStatus("Получено некорректное сообщение чата.", isConnected: true);
                return;
            }

            if (!string.IsNullOrWhiteSpace(message.PlayerId))
            {
                _playerNames[message.PlayerId] = sender;
            }

            ChatHistoryListBox.Items.Add($"[{sender}]: {text}");
            ChatHistoryListBox.ScrollIntoView(
                ChatHistoryListBox.Items[ChatHistoryListBox.Items.Count - 1]);
        }
        else if (message.Type == "ERROR")
        {
            var error = message.Payload.ValueKind == JsonValueKind.Object
                && message.Payload.TryGetProperty("error", out var errorValue)
                ? errorValue.GetString()
                : null;
            if (LobbyScreen.IsVisible)
            {
                _isJoiningRoom = false;
                RoomListBox.SelectedItem = null;
            }

            SetStatus(error ?? "Сервер отклонил запрос.", isConnected: true);
        }
    }

    // Игровое управление и чат.
    private async void ChatSendButton_Click(object sender, RoutedEventArgs e)
    {
        await SendChatMessageAsync();
    }

    private async void ChatInputTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        await SendChatMessageAsync();
    }

    private async Task SendChatMessageAsync()
    {
        var text = ChatInputTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var client = _client;
        if (!_isInGame || client is null || !client.IsConnected)
        {
            SetStatus("Войдите в игру, чтобы отправлять сообщения.", isConnected: false);
            return;
        }

        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "CHAT_SEND",
                GameId = _gameId,
                Payload = JsonSerializer.SerializeToElement(new { text })
            });
            ChatInputTextBox.Clear();
            ChatInputTextBox.Focus();
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException)
        {
            client.Disconnect();
            _isInGame = false;
            _gameId = null;
            SetStatus($"Не удалось отправить сообщение: {exception.Message}", isConnected: false);
        }
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.TextBox)
        {
            return;
        }

        var direction = e.Key switch
        {
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null
        };
        if (direction is null)
        {
            return;
        }

        e.Handled = true;
        if (e.IsRepeat)
        {
            return;
        }

        var client = _client;
        if (!_isInGame || client is null || !client.IsConnected)
        {
            return;
        }

        try
        {
            await client.SendAsync(new NetworkMessage
            {
                Type = "CAR_INPUT",
                GameId = _gameId,
                Payload = JsonSerializer.SerializeToElement(new { direction })
            });
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidOperationException)
        {
            client.Disconnect();
            _isInGame = false;
            _gameId = null;
            SetStatus($"Не удалось отправить управление: {exception.Message}", isConnected: false);
        }
    }

    // Обновление игрового состояния и реакция на окончание игры.
    private void UpdateGameState(GameStatePayload state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _gameBoardRenderer.Update(state);
        PlayersListBox.ItemsSource = state.Players.Select(player => new PlayerListItem(
            GetPlayerDisplayName(player),
            player.IsDead ? Brushes.Gray : GameBoardRenderer.CreatePlayerBrush(player.Color)))
            .ToArray();

        if (_playerId is null)
        {
            return;
        }

        var currentPlayer = state.Players.FirstOrDefault(player =>
            string.Equals(player.Id, _playerId, StringComparison.Ordinal));
        if (currentPlayer?.Score is int score)
        {
            CurrentScoreTextBlock.Text = $"Счёт: {score}";
        }

        if (_hasShownDeathMessage)
        {
            return;
        }

        if (currentPlayer?.IsDead == true)
        {
            _isInGame = false;
            DeathActionsPanel.Visibility = Visibility.Visible;
            _hasShownDeathMessage = true;
            MessageBox.Show(
                this,
                "Вы врезались! Игра окончена",
                "Игра окончена",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private string GetPlayerDisplayName(PlayerStatePayload player)
    {
        if (!string.IsNullOrWhiteSpace(player.Name))
        {
            return player.Name;
        }

        if (!string.IsNullOrWhiteSpace(player.Id)
            && _playerNames.TryGetValue(player.Id, out var playerName))
        {
            return playerName;
        }

        return player.Id;
    }

    // Общие методы обновления интерфейса и чтения полей JSON.
    private void SetStatus(string text, bool isConnected)
    {
        StatusText.Text = text;
        ConnectionIndicator.Fill = isConnected
            ? System.Windows.Media.Brushes.ForestGreen
            : System.Windows.Media.Brushes.Gray;
        JoinButton.IsEnabled = isConnected && !_isAuthenticated && !_isAuthenticating;
        var canUseLobbyControls = isConnected && _isAuthenticated && !_isJoiningRoom;
        RoomListBox.IsEnabled = canUseLobbyControls;
        CreateGameButton.IsEnabled = canUseLobbyControls;
        RefreshRoomsButton.IsEnabled = canUseLobbyControls;
        ChatInputTextBox.IsEnabled = isConnected && _isInGame;
        ChatSendButton.IsEnabled = isConnected && _isInGame;
    }

    private static string? GetStringProperty(JsonElement payload, string propertyName)
    {
        return payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    // Освобождение сетевых ресурсов при закрытии окна.
    protected override void OnClosed(EventArgs e)
    {
        _client?.Dispose();
        base.OnClosed(e);
    }

    // Модели данных для ответов сервера.
    private sealed class ScoresListPayload
    {
        public List<ScoreEntryPayload> Scores { get; set; } = new();
    }

    private sealed class ScoreEntryPayload
    {
        public string PlayerName { get; set; } = string.Empty;
        public int Score { get; set; }
    }

    private sealed record PlayerListItem(string Name, Brush Color);

    private sealed class GameListResponsePayload
    {
        public List<GameRoomListItem>? Rooms { get; set; }
    }

    private sealed class GameRoomListItem
    {
        public string RoomId { get; set; } = string.Empty;
        public int PlayerCount { get; set; }

        public override string ToString()
        {
            return $"{RoomId} — игроков: {PlayerCount}";
        }
    }

    // Отрисовка игрового поля и машин игроков.
    private sealed class GameBoardRenderer : FrameworkElement
    {
        private const double CellSize = 10;
        private static readonly Brush PaintedCellBrush = CreateFrozenBrush(Color.FromRgb(51, 51, 51));
        private GameStatePayload _state = new();

        public void Update(GameStatePayload state)
        {
            _state = state;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            drawingContext.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));

            foreach (var cell in _state.PaintedCells)
            {
                drawingContext.DrawRectangle(
                    PaintedCellBrush,
                    null,
                    new Rect(cell.X * CellSize, cell.Y * CellSize, CellSize, CellSize));
            }

            foreach (var player in _state.Players)
            {
                var brush = player.IsDead
                    ? Brushes.Gray
                    : CreatePlayerBrush(player.Color);
                var center = new Point(
                    (player.X + 0.5) * CellSize,
                    (player.Y + 0.5) * CellSize);

                if (player.Floor != 0)
                {
                    drawingContext.PushOpacity(0.4);
                }

                drawingContext.DrawEllipse(brush, null, center, 4, 4);

                if (player.Floor != 0)
                {
                    drawingContext.Pop();
                }
            }
        }

        public static Brush CreatePlayerBrush(string color)
        {
            var parsedColor = ColorConverter.ConvertFromString(color);
            if (parsedColor is not Color playerColor)
            {
                throw new FormatException($"Invalid player color: {color}.");
            }

            return CreateFrozenBrush(playerColor);
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
