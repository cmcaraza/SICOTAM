using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Itzamna.Itdl;
using SICOTAM.Protocol;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private readonly IItdlController _itdlController;
    private readonly ITacticalLogService _logService;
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

    public ChatViewModel(IItdlController itdlController, ITacticalLogService logService)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        _itdlController.HeartbeatReceived += OnHeartbeatReceived;
        _itdlController.ChatReceived += OnChatReceived;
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
        var ts = DateTime.Now.ToString("HH:mm:ss");

        if (sent)
        {
            string localTag = _itdlController.LocalNameCpa ?? "LOCAL";
            Messages.Add($"[{ts}] {localTag}: {text}");
            _logService.Log("TX-CHAT", $"Enviado por {localTag} | {text.Length} chars");
        }
        else
        {
            Messages.Add($"[{ts}] [NO ENVIADO] Enlace ITDL inactivo.");
            _logService.Log("TX-ERR", "Intento de envio de chat con enlace ITDL inactivo.");
        }
    }

    private void OnHeartbeatReceived(string nameCpa, string senderIp, byte[] idTactico)
    {
        _onlineNodes[senderIp] = (nameCpa, DateTime.UtcNow);
        RefreshOnlineNodes();
    }

    private void OnChatReceived(string nameCpa, string senderIp, TacticalChat chat)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var ts = DateTime.Now.ToString("HH:mm:ss");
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
}