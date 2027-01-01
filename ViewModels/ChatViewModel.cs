using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Itzamna.Itdl;
using SICOTAM.Persistence;
using SICOTAM.Persistence.Entities;
using SICOTAM.Protocol;

namespace SICOTAM.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private const int RecentHistoryLimit = ItdlConstants.ChatInitialHistoryLimit;
    private const int HistoryPageSize = ItdlConstants.ChatHistoryPageSize;

    private readonly IItdlController _itdlController;
    private readonly IMissionDatabaseService _missionDb;
    private readonly object _historySync = new();
    private readonly HashSet<string> _loadedMessageIds = new(StringComparer.OrdinalIgnoreCase);

    private long _oldestLoadedTimestampMs = long.MaxValue;
    private string _oldestLoadedIdHex = string.Empty;
    private int _remainingOlderCount;
    private bool _isLoadingHistory;
    private bool _isPanelOpen;

    public ObservableCollection<string> Messages { get; } = [];

    [ObservableProperty]
    private string _outgoingMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadMessages))]
    private int _unreadCount;

    [ObservableProperty]
    private int _onlineNodesCount;

    [ObservableProperty]
    private string _onlineNodesSummary = "Sin nodos remotos detectados.";

    [ObservableProperty]
    private bool _hasMoreHistory;

    [ObservableProperty]
    private string _loadHistoryButtonText = "VER HISTORIAL";

    public bool HasUnreadMessages => UnreadCount > 0;

    public ChatViewModel(IItdlController itdlController, IMissionDatabaseService missionDb)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));

        _itdlController.OnlineNodesChanged += OnOnlineNodesChanged;
        _itdlController.ChatReceived += OnChatReceived;
        _itdlController.ChatSent += OnChatSent;

        ApplyOnlineNodesSnapshot(_itdlController.GetOnlineNodesSnapshot());
    }

    public async Task LoadHistoryAsync()
    {
        int totalCount = await _missionDb.GetChatMessageCountAsync().ConfigureAwait(false);
        IReadOnlyList<ChatMessageEntity> history =
            await _missionDb.GetRecentChatMessagesAsync(RecentHistoryLimit).ConfigureAwait(false);

        int remaining = Math.Max(0, totalCount - history.Count);

        lock (_historySync)
        {
            _loadedMessageIds.Clear();
            foreach (var msg in history)
            {
                if (!string.IsNullOrWhiteSpace(msg.IdMensajeHex))
                    _loadedMessageIds.Add(msg.IdMensajeHex);
            }

            if (history.Count > 0)
            {
                _oldestLoadedTimestampMs = history[0].TimestampMs;
                _oldestLoadedIdHex = history[0].IdMensajeHex;
            }
            else
            {
                _oldestLoadedTimestampMs = long.MaxValue;
                _oldestLoadedIdHex = string.Empty;
            }

            _remainingOlderCount = remaining;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Clear();
            UnreadCount = 0;

            foreach (var msg in history)
            {
                string ts = FormatTimestamp(msg.TimestampMs);
                Messages.Add($"[{ts}] {msg.SenderName}: {msg.Mensaje}");
            }

            UpdateHistoryButtonState(remaining);
        });
    }

    [RelayCommand]
    private async Task LoadMoreHistoryAsync()
    {
        long beforeTs;
        string beforeId;

        lock (_historySync)
        {
            if (_isLoadingHistory || _remainingOlderCount <= 0 || _oldestLoadedTimestampMs == long.MaxValue)
                return;

            _isLoadingHistory = true;
            beforeTs = _oldestLoadedTimestampMs;
            beforeId = _oldestLoadedIdHex;
        }

        try
        {
            IReadOnlyList<ChatMessageEntity> older = await _missionDb
                .GetOlderChatMessagesAsync(beforeTs, beforeId, HistoryPageSize)
                .ConfigureAwait(false);

            var toPrepend = new List<ChatMessageEntity>(older.Count);
            int remaining;

            lock (_historySync)
            {
                foreach (var msg in older)
                {
                    if (string.IsNullOrWhiteSpace(msg.IdMensajeHex) || _loadedMessageIds.Add(msg.IdMensajeHex))
                    {
                        toPrepend.Add(msg);
                    }
                }

                if (older.Count > 0)
                {
                    _oldestLoadedTimestampMs = older[0].TimestampMs;
                    _oldestLoadedIdHex = older[0].IdMensajeHex;
                    _remainingOlderCount = older.Count < HistoryPageSize
                        ? 0
                        : Math.Max(0, _remainingOlderCount - toPrepend.Count);
                }
                else
                {
                    _remainingOlderCount = 0;
                }

                remaining = _remainingOlderCount;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                for (int i = 0; i < toPrepend.Count; i++)
                {
                    var msg = toPrepend[i];
                    string ts = FormatTimestamp(msg.TimestampMs);
                    Messages.Insert(i, $"[{ts}] {msg.SenderName}: {msg.Mensaje}");
                }

                UpdateHistoryButtonState(remaining);
            });
        }
        finally
        {
            lock (_historySync)
            {
                _isLoadingHistory = false;
            }
        }
    }

    public void SetPanelOpen(bool isOpen)
    {
        _isPanelOpen = isOpen;
        if (isOpen && UnreadCount > 0)
        {
            MainThread.BeginInvokeOnMainThread(() => UnreadCount = 0);
        }
    }

    public void ClearSessionState()
    {
        lock (_historySync)
        {
            _loadedMessageIds.Clear();
            _oldestLoadedTimestampMs = long.MaxValue;
            _oldestLoadedIdHex = string.Empty;
            _remainingOlderCount = 0;
            _isLoadingHistory = false;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Clear();
            OutgoingMessage = string.Empty;
            UnreadCount = 0;
            HasMoreHistory = false;
            LoadHistoryButtonText = "VER HISTORIAL";
            OnlineNodesCount = 0;
            OnlineNodesSummary = "Sin nodos remotos detectados.";
        });
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        if (string.IsNullOrWhiteSpace(OutgoingMessage))
            return;

        string text = OutgoingMessage.Trim();
        OutgoingMessage = string.Empty;

        await SendTacticalTextAsync(text);
    }

    [RelayCommand]
    private Task SendQuickReplyAsync(string? quickText) => SendTacticalTextAsync(quickText);

    public async Task<bool> SendTacticalTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string cleanText = text.Trim();
        bool sent = await _itdlController.SendChatAsync(cleanText);
        if (!sent)
        {
            var ts = DateTime.Now.ToString("HH:mm:ss");
            MainThread.BeginInvokeOnMainThread(() =>
                Messages.Add($"[{ts}] [NO ENVIADO] Enlace ITDL inactivo."));
        }

        return sent;
    }

    private void OnOnlineNodesChanged(IReadOnlyList<ActiveNodeState> snapshot)
    {
        ApplyOnlineNodesSnapshot(snapshot);
    }

    private void ApplyOnlineNodesSnapshot(IReadOnlyList<ActiveNodeState> snapshot)
    {
        int count = snapshot.Count;
        string summary = count == 0
            ? "Sin nodos remotos detectados."
            : string.Join(Environment.NewLine, snapshot.Select(FormatActiveNodeLine));

        MainThread.BeginInvokeOnMainThread(() =>
        {
            OnlineNodesCount = count;
            OnlineNodesSummary = summary;
        });
    }

    private static string FormatActiveNodeLine(ActiveNodeState node)
    {
        var badges = new List<string>(5);
        if (node.IsRfActive) badges.Add("[RF]");
        if (node.IsWanActive) badges.Add("[WAN]");
        if (node.IsWanHub) badges.Add("[HUB]");
        if (node.IsGateway) badges.Add("[GW]");
        if (node.IsBftTransmitting) badges.Add("[BFT]");

        string badgeSuffix = badges.Count > 0 ? $" {string.Join(' ', badges)}" : string.Empty;
        return $"• {node.NameCpa} ({node.LastIp}){badgeSuffix}";
    }

    private void OnChatSent(string localName, TacticalChat chat)
    {
        _ = _missionDb.SaveChatMessageAsync(chat, localName, isOutgoing: true);
        TrackLiveMessageId(chat);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            string ts = FormatTimestamp(chat.Timestamp);
            Messages.Add($"[{ts}] {localName}: {chat.Mensaje}");
        });
    }

    private void OnChatReceived(string nameCpa, string senderIp, TacticalChat chat)
    {
        _ = _missionDb.SaveChatMessageAsync(chat, nameCpa, isOutgoing: false);
        TrackLiveMessageId(chat);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            string ts = FormatTimestamp(chat.Timestamp);
            Messages.Add($"[{ts}] {nameCpa}: {chat.Mensaje}");

            if (!_isPanelOpen)
            {
                UnreadCount++;
            }
        });
    }

    private void TrackLiveMessageId(TacticalChat chat)
    {
        if (chat.IdMensaje.IsEmpty)
            return;

        string idHex = Convert.ToHexString(chat.IdMensaje.Span);
        lock (_historySync)
        {
            _loadedMessageIds.Add(idHex);
        }
    }

    private void UpdateHistoryButtonState(int remaining)
    {
        HasMoreHistory = remaining > 0;
        if (remaining > 0)
        {
            int nextBatch = Math.Min(remaining, HistoryPageSize);
            LoadHistoryButtonText = $"VER HISTORIAL (+{nextBatch} / {remaining})";
        }
        else
        {
            LoadHistoryButtonText = "VER HISTORIAL";
        }
    }

    private static string FormatTimestamp(long timestampMs)
    {
        if (timestampMs <= 0)
            return DateTime.Now.ToString("HH:mm:ss");

        return DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime().ToString("HH:mm:ss");
    }
}