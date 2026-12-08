using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Itzamna.Itdl;
using SICOTAM.Protocol;

namespace SICOTAM.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private readonly IItdlController _itdlController;
    private readonly ConcurrentDictionary<string, DateTime> _onlineNodes = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<string> Messages { get; } = [];

    [ObservableProperty]
    private string _outgoingMessage = string.Empty;

    public ChatViewModel(IItdlController itdlController)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));

        _itdlController.StatusChanged += OnStatusChanged;
        _itdlController.HeartbeatReceived += OnHeartbeatReceived;
        _itdlController.ChatReceived += OnChatReceived;
    }

    public void AddSystemLog(string text)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var ts = DateTime.Now.ToString("HH:mm:ss");
            Messages.Add($"[{ts}] SYS: {text}");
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
        }
        else
        {
            Messages.Add($"[{ts}] ERROR TX: Enlace ITDL inactivo. Mensaje no enviado.");
        }
    }

    private void OnStatusChanged(string status) => AddSystemLog(status);

    private void OnHeartbeatReceived(string nameCpa, string senderIp, byte[] idTactico)
    {
        bool isFirstContact = !_onlineNodes.ContainsKey(senderIp);
        _onlineNodes[senderIp] = DateTime.UtcNow;

        if (isFirstContact)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                var ts = DateTime.Now.ToString("HH:mm:ss");
                Messages.Add($"[{ts}] ENLACE ONLINE: {nameCpa} ({senderIp})");
            });
        }
    }

    private void OnChatReceived(string nameCpa, string senderIp, TacticalChat chat)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var ts = DateTime.Now.ToString("HH:mm:ss");
            Messages.Add($"[{ts}] {nameCpa}: {chat.Mensaje}");
        });
    }
}