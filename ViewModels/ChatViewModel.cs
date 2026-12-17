using System.Collections.Concurrent;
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
    private const int RecentHistoryLimit = 15;

    private readonly IItdlController _itdlController;
    private readonly IMissionDatabaseService _missionDb;
    private readonly ConcurrentDictionary<string, (string NameCpa, DateTime LastSeenUtc)> _onlineNodes =
        new(StringComparer.OrdinalIgnoreCase);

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

    public bool HasUnreadMessages => UnreadCount > 0;

    public ChatViewModel(IItdlController itdlController, IMissionDatabaseService missionDb)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));

        _itdlController.HeartbeatReceived += OnHeartbeatReceived;
        _itdlController.ChatReceived += OnChatReceived;
        _itdlController.ChatSent += OnChatSent;
    }

    public async Task LoadHistoryAsync()
    {
        IReadOnlyList<ChatMessageEntity> history =
            await _missionDb.GetRecentChatMessagesAsync(RecentHistoryLimit).ConfigureAwait(false);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Clear();
            UnreadCount = 0;

            foreach (var msg in history)
            {
                string ts = FormatTimestamp(msg.TimestampMs);
                Messages.Add($"[{ts}] {msg.SenderName}: {msg.Mensaje}");
            }
        });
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
        _onlineNodes.Clear();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Clear();
            OutgoingMessage = string.Empty;
            UnreadCount = 0;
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

        bool sent = await _itdlController.SendChatAsync(text);
        if (!sent)
        {
            var ts = DateTime.Now.ToString("HH:mm:ss");
            Messages.Add($"[{ts}] [NO ENVIADO] Enlace ITDL inactivo.");
        }
    }

    private void OnHeartbeatReceived(string nameCpa, string senderIp, byte[] idTactico)
    {
        _onlineNodes[senderIp] = (nameCpa, DateTime.UtcNow);
        RefreshOnlineNodes();
    }

    private void OnChatSent(string localName, TacticalChat chat)
    {
        _ = _missionDb.SaveChatMessageAsync(chat, localName, isOutgoing: true);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            string ts = FormatTimestamp(chat.Timestamp);
            Messages.Add($"[{ts}] {localName}: {chat.Mensaje}");
        });
    }

    private void OnChatReceived(string nameCpa, string senderIp, TacticalChat chat)
    {
        _ = _missionDb.SaveChatMessageAsync(chat, nameCpa, isOutgoing: false);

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

    private void RefreshOnlineNodes()
    {
        var snapshot = _onlineNodes.ToArray();
        int count = snapshot.Length;
        string summary = count == 0
            ? "Sin nodos remotos detectados."
            : string.Join(Environment.NewLine, snapshot.Select(kv => $"• {kv.Value.NameCpa} ({kv.Key})"));

        MainThread.BeginInvokeOnMainThread(() =>
        {
            OnlineNodesCount = count;
            OnlineNodesSummary = summary;
        });
    }

    private static string FormatTimestamp(long timestampMs)
    {
        if (timestampMs <= 0)
            return DateTime.Now.ToString("HH:mm:ss");

        return DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime().ToString("HH:mm:ss");
    }
}