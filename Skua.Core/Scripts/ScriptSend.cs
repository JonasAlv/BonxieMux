using Skua.Core.Interfaces;

namespace Skua.Core.Scripts;

public class ScriptSend : IScriptSend
{
    public ScriptSend(Lazy<IFlashUtil> flash, Lazy<IScriptManager> manager)
    {
        _lazyFlash = flash;
        _lazyManager = manager;
    }

    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly Lazy<IScriptManager> _lazyManager;
    private IFlashUtil Flash => _lazyFlash.Value;
    private IScriptManager Manager => _lazyManager.Value;

    public void Packet(string packet, string type = "String")
    {
        Flash.CallGameFunction($"sfc.send{type}", packet);
    }

    public Task PacketSpam(string packet, string type, int delay, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return RunSpamLoop(() => Packet(packet, type), delay, token);
    }

    public void ClientPacket(string packet, string type = "str")
    {
        Flash.Call("sendClientPacket", packet, type);
    }

    public Task ClientPacketSpam(string packet, string type, int delay, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return RunSpamLoop(() => ClientPacket(packet, type), delay, token);
    }

    private Task RunSpamLoop(Action sendAction, int delay, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delay);
        return Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && !Manager.ShouldExit)
            {
                sendAction();
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }, token);
    }

    public void Whisper(string name, string message)
    {
        Flash.CallGameFunction("sfc.sendString", $"%xt%zm%whisper%1%{message}%{name}%");
    }

    public void ClientServer(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "server");
    }

    public void ClientModerator(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "moderator");
    }

    public void ClientWarning(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "warning");
    }

    public void ClientEvent(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "event");
    }

    public void ClientGuild(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "guild");
    }

    public void ClientWhisper(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "whisper");
    }

    public void ClientZone(string message, string sentBy = "Skua")
    {
        SendMSGPacket(message, sentBy, "zone");
    }

    private void SendMSGPacket(string message, string sentBy, string messageType)
    {
        Flash.Call("sendClientPacket", $"%xt%chatm%0%{messageType}~{message}%{sentBy}%", "str");
    }
}